namespace PipelineMonitor.Core;

public sealed class MonitorEngine(
    IPipelineProvider provider,
    IMonitorStateStore store,
    TimeProvider clock) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, WatchHealth> _health = [];
    private readonly Dictionary<string, int> _failures = [];
    private readonly Dictionary<string, DateTimeOffset> _organizationRetry = new(StringComparer.OrdinalIgnoreCase);
    private bool _initialized;
    private int _refreshRequested;

    public MonitorState State { get; private set; } = new();

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_initialized)
            {
                State = await store.LoadAsync(cancellationToken);
                State.Preferences.Validate();
                _initialized = true;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AddAsync(Watch watch, CancellationToken cancellationToken)
    {
        await ChangeAsync(state =>
        {
            if (state.Watches.Any(existing => existing.Key == watch.Key))
            {
                throw new ArgumentException("This pipeline or run is already monitored.");
            }
            if (watch.Pipeline.DefinitionId <= 0 || watch.RunId is <= 0)
            {
                throw new ArgumentException("Select a valid pipeline and, for one-time monitoring, a run.");
            }
            return state with { Watches = [.. state.Watches, watch] };
        }, cancellationToken);
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken)
    {
        await ChangeAsync(state =>
        {
            if (!state.Watches.Any(watch => watch.Key == key))
            {
                throw new ArgumentException("This selection is no longer monitored. Refresh the management list.");
            }
            return state with { Watches = state.Watches.Where(watch => watch.Key != key).ToList() };
        }, cancellationToken, () => ClearHealth(key));
    }

    public async Task RemovePipelineAsync(string pipelineKey, CancellationToken cancellationToken)
    {
        await ChangeAsync(state =>
        {
            if (!state.Watches.Any(watch => watch.Pipeline.Key == pipelineKey))
            {
                throw new ArgumentException("This pipeline is no longer monitored.");
            }
            return state with { Watches = state.Watches.Where(watch => watch.Pipeline.Key != pipelineKey).ToList() };
        }, cancellationToken, () =>
        {
            foreach (string key in _health.Keys.Concat(_failures.Keys).Distinct()
                .Where(key => key.StartsWith(pipelineKey + "/", StringComparison.Ordinal)).ToArray())
            {
                ClearHealth(key);
            }
        });
    }

    public async Task UpdateWatchAsync(string key, string branch, bool enabled, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(branch);
        branch = branch.Trim();
        if (branch.Any(char.IsControl))
        {
            throw new ArgumentException("The branch filter cannot contain control characters.");
        }
        await ChangeAsync(state =>
        {
            Watch watch = state.Watches.FirstOrDefault(watch => watch.Key == key)
                ?? throw new ArgumentException("This selection is no longer monitored. Refresh the management list.");
            if (watch.RunId is not null && branch.Length > 0)
            {
                throw new ArgumentException("A branch filter applies only to pipeline monitoring, not to a specific run.");
            }
            bool branchChanged = watch.Branch != branch;
            Watch replacement = watch with
            {
                Branch = branch,
                Enabled = enabled,
                Checkpoint = branchChanged ? null : watch.Checkpoint,
                Runs = branchChanged ? [] : watch.Runs,
            };
            return state with { Watches = state.Watches.Select(item => item.Key == key ? replacement : item).ToArray() };
        }, cancellationToken, () => ClearHealth(key));
    }

    public async Task<MonitorUpdate> GetSnapshotAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureInitialized();
            return CreateUpdate([]);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void ClearHealth(string key)
    {
        _health.Remove(key);
        _failures.Remove(key);
    }

    public Task SetAlwaysOnTopAsync(bool alwaysOnTop, CancellationToken cancellationToken) =>
        ChangeAsync(state => state with { Preferences = state.Preferences with { AlwaysOnTop = alwaysOnTop } }, cancellationToken);

    public Task SaveHoverButtonPositionAsync(double left, double top, CancellationToken cancellationToken)
    {
        var preferences = State.Preferences with { HoverButtonLeft = left, HoverButtonTop = top };
        preferences.Validate();
        return ChangeAsync(state => state with
        {
            Preferences = state.Preferences with { HoverButtonLeft = left, HoverButtonTop = top },
        }, cancellationToken);
    }

    public async Task SavePreferencesAsync(MonitorPreferences preferences, CancellationToken cancellationToken)
    {
        preferences.Validate();
        bool pollingChanged = State.Preferences.ActivePollSeconds != preferences.ActivePollSeconds
            || State.Preferences.IdlePollSeconds != preferences.IdlePollSeconds;
        await ChangeAsync(state => state with { Preferences = preferences }, cancellationToken);
        if (pollingChanged)
        {
            RequestRefresh();
        }
    }

    public void RequestRefresh() => Interlocked.Exchange(ref _refreshRequested, 1);

    private async Task ChangeAsync(Func<MonitorState, MonitorState> change, CancellationToken cancellationToken, Action? onSaved = null)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureInitialized();
            MonitorState next = change(State);
            await store.SaveAsync(next, cancellationToken);
            State = next;
            onSaved?.Invoke();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MonitorUpdate> PollAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureInitialized();
            if (Interlocked.Exchange(ref _refreshRequested, 0) == 1)
            {
                _health.Clear();
            }
            var watches = State.Watches.ToList();
            var notified = State.NotifiedEvents.ToHashSet(StringComparer.Ordinal);
            var notifications = new List<MonitorEvent>();
            var details = new Dictionary<string, RunSnapshot>();
            bool changed = false;
            for (int index = 0; index < watches.Count; index++)
            {
                Watch watch = watches[index];
                if (!watch.Enabled)
                {
                    continue;
                }
                DateTimeOffset now = clock.GetUtcNow();
                if (_organizationRetry.TryGetValue(watch.Pipeline.Organization, out DateTimeOffset retry) && retry > now)
                {
                    _health[watch.Key] = new(watch.Key, watch.Checkpoint, "Azure DevOps rate limit: waiting before retrying.", retry);
                    continue;
                }
                if (_health.TryGetValue(watch.Key, out WatchHealth? health) && health.NextPoll > now)
                {
                    continue;
                }
                try
                {
                    var snapshots = new List<RunSnapshot>();
                    if (watch.RunId is int runId)
                    {
                        snapshots.Add(await GetDetailsAsync(watch.Pipeline, runId, details, cancellationToken));
                    }
                    else
                    {
                        IReadOnlyList<RunSnapshot> summaries = await provider.ListRunsAsync(
                            watch.Pipeline, watch.Checkpoint?.Subtract(TimeSpan.FromMinutes(5)), cancellationToken);
                        foreach (RunSnapshot summary in summaries)
                        {
                            if (!MatchesBranch(watch, summary))
                            {
                                continue;
                            }
                            RunSnapshot? previous = watch.Runs.FirstOrDefault(run => run.Id == summary.Id);
                            snapshots.Add(previous is { IsActive: false } && previous.Status == summary.Status && previous.FinishedAt == summary.FinishedAt
                                ? previous
                                : await GetDetailsAsync(watch.Pipeline, summary.Id, details, cancellationToken));
                        }
                        foreach (RunSnapshot active in watch.Runs.Where(run => run.IsActive && snapshots.All(current => current.Id != run.Id)))
                        {
                            snapshots.Add(await GetDetailsAsync(watch.Pipeline, active.Id, details, cancellationToken));
                        }
                    }

                    foreach (RunSnapshot run in snapshots)
                    {
                        foreach (MonitorEvent notification in GetEvents(watch, run))
                        {
                            if (notified.Add(notification.Key))
                            {
                                notifications.Add(notification);
                            }
                        }
                    }
                    RunSnapshot[] retained = snapshots.Concat(watch.Runs)
                        .DistinctBy(run => run.Key).OrderByDescending(run => run.QueuedAt).ThenByDescending(run => run.Id).ToArray();
                    watches[index] = watch with
                    {
                        Checkpoint = now,
                        Runs = retained.Where(run => run.IsActive)
                            .Concat(retained.DistinctBy(run => run.Branch))
                            .Concat(retained.Where(run => !run.IsActive).Take(20)).DistinctBy(run => run.Key).ToArray(),
                    };
                    int interval = watches[index].Runs.Any(run => run.IsActive)
                        ? State.Preferences.ActivePollSeconds : State.Preferences.IdlePollSeconds;
                    _health[watch.Key] = new(watch.Key, now, null, clock.GetUtcNow().AddSeconds(interval));
                    _failures.Remove(watch.Key);
                    changed = true;
                }
                catch (ProviderException exception)
                {
                    int failures = _failures.GetValueOrDefault(watch.Key) + 1;
                    _failures[watch.Key] = Math.Min(failures, 10);
                    TimeSpan delay = exception.RetryAfter ?? TimeSpan.FromSeconds(Math.Min(900, 15 * Math.Pow(2, Math.Min(failures, 6))));
                    DateTimeOffset next = clock.GetUtcNow().Add(delay);
                    if (exception.RetryAfter is not null)
                    {
                        _organizationRetry[watch.Pipeline.Organization] = next;
                    }
                    _health[watch.Key] = new(watch.Key, watch.Checkpoint, exception.Message, next);
                }
            }
            if (changed)
            {
                MonitorState next = State with
                {
                    Watches = watches,
                    NotifiedEvents = State.NotifiedEvents.Concat(notifications.Select(notification => notification.Key)).Distinct().TakeLast(4096).ToArray(),
                };
                bool saved = false;
                try
                {
                    await store.SaveAsync(next, cancellationToken);
                    State = next;
                    saved = true;
                }
                finally
                {
                    if (!saved)
                    {
                        _health.Clear();
                    }
                }
            }
            return CreateUpdate(notifications);
        }
        finally
        {
            _gate.Release();
        }
    }

    private MonitorUpdate CreateUpdate(IReadOnlyList<MonitorEvent> notifications) =>
        new(State, State.Watches.Select(watch =>
            _health.GetValueOrDefault(watch.Key) ?? new WatchHealth(watch.Key, watch.Checkpoint, null,
                watch.Enabled ? clock.GetUtcNow() : DateTimeOffset.MaxValue)).ToArray(), notifications);

    private async Task<RunSnapshot> GetDetailsAsync(PipelineReference pipeline, int id, Dictionary<string, RunSnapshot> cache, CancellationToken cancellationToken)
    {
        string key = $"{pipeline.Key}/{id}";
        if (!cache.TryGetValue(key, out RunSnapshot? run))
        {
            run = await provider.GetRunAsync(pipeline, id, cancellationToken);
            cache.Add(key, run);
        }
        return run;
    }

    private static bool MatchesBranch(Watch watch, RunSnapshot run) =>
        watch.Branch.Length == 0 || run.Branch == watch.Branch || run.Branch == $"refs/heads/{watch.Branch}";

    private static IEnumerable<MonitorEvent> GetEvents(Watch watch, RunSnapshot run)
    {
        if (watch.Checkpoint is not DateTimeOffset checkpoint)
        {
            yield break;
        }
        RunSnapshot? previous = watch.Runs.FirstOrDefault(item => item.Id == run.Id);
        if (!run.IsActive && (previous is { IsActive: true } || run.FinishedAt > checkpoint))
        {
            yield return new($"{run.Key}/finished/{run.FinishedAt:O}/{run.Status}",
                run.Status == PipelineStatus.SucceededWithIssues ? "Run completed with warnings" : $"Run {run.Status.ToString().ToLowerInvariant()}",
                $"{run.Pipeline.Name} #{run.Number} ({run.Branch})");
        }
        foreach (StageSnapshot stage in run.Stages.Where(stage => stage.Status == PipelineStatus.WaitingForApproval))
        {
            StageSnapshot? old = previous?.Stages.FirstOrDefault(item => item.Id == stage.Id && item.Attempt == stage.Attempt);
            if (old?.Status != PipelineStatus.WaitingForApproval)
            {
                yield return new($"{run.Key}/approval/{stage.Id}/{stage.Attempt}", "Approval needed",
                    $"{run.Pipeline.Name} #{run.Number}: {stage.Name}");
            }
        }
        foreach (StageSnapshot stage in run.Stages.Where(stage => stage.Status == PipelineStatus.Failed))
        {
            StageSnapshot? old = previous?.Stages.FirstOrDefault(item => item.Id == stage.Id && item.Attempt == stage.Attempt);
            if (old?.Status != PipelineStatus.Failed && (previous is not null || stage.FinishedAt > checkpoint))
            {
                yield return new($"{run.Key}/failed/{stage.Id}/{stage.Attempt}", "Stage failed",
                    $"{run.Pipeline.Name} #{run.Number}: {stage.Name}");
            }
        }
    }

    private void EnsureInitialized()
    {
        if (!_initialized)
        {
            throw new InvalidOperationException("Load monitoring settings before changing or polling them.");
        }
    }

    public void Dispose() => _gate.Dispose();
}
