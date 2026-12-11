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
        watch.Cleanup.Validate();
        watch.ValidateVisibleRunLimit();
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

    public Task SetVisibleRunLimitAsync(string key, int? limit, CancellationToken cancellationToken) =>
        ChangeAsync(state =>
        {
            Watch watch = state.Watches.FirstOrDefault(item => item.Key == key && item.RunId is null)
                ?? throw new ArgumentException("This pipeline is no longer followed as a set.");
            Watch replacement = watch with { VisibleRunLimit = limit };
            replacement.ValidateVisibleRunLimit();
            return state with { Watches = state.Watches.Select(item => item.Key == key ? replacement : item).ToArray() };
        }, cancellationToken);

    public Task FollowNewerRunAsync(string key, int runId, bool replace, CancellationToken cancellationToken) =>
        ChangeAsync(state =>
        {
            Watch watch = state.Watches.FirstOrDefault(item => item.Key == key && item.RunId is not null)
                ?? throw new ArgumentException("The original run is no longer monitored.");
            DateTimeOffset cutoff = RunVisibility.Cutoff(clock.GetUtcNow());
            RunSnapshot candidate = watch.NewerRuns.FirstOrDefault(run => run.Id == runId && run.QueuedAt >= cutoff)
                ?? throw new ArgumentException("This newer run is no longer available. Reopen the list.");
            if (!watch.Runs.Any(run => run.QueuedAt >= cutoff))
            {
                throw new ArgumentException("The original run is outside the 30-day monitoring window.");
            }
            Watch next = new(watch.Pipeline, candidate.Id) { Runs = [candidate], Enabled = !replace || watch.Enabled };
            bool alreadyWatched = state.Watches.Any(item => item.Key == next.Key);
            if (alreadyWatched && !replace)
            {
                throw new ArgumentException("This run is already monitored.");
            }
            IEnumerable<Watch> remaining = state.Watches.Where(item => !replace || item.Key != key);
            return state with { Watches = (alreadyWatched ? remaining : remaining.Append(next)).ToArray() };
        }, cancellationToken, () => { if (replace) ClearHealth(key); });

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

    public Task DismissRunAsync(string watchKey, int runId, CancellationToken cancellationToken)
    {
        string? pinKey = null;
        return ChangeAsync(state =>
        {
            RunSnapshot? run = state.Watches.FirstOrDefault(watch => watch.Key == watchKey)?.Runs.FirstOrDefault(run => run.Id == runId);
            if (run is null || run.Status is not (PipelineStatus.Succeeded or PipelineStatus.SucceededWithIssues or PipelineStatus.Cancelled or PipelineStatus.Failed))
            {
                throw new ArgumentException("Only a monitored run that succeeded (with or without warnings), failed, or was cancelled can be removed.");
            }
            pinKey = run.Key;
            return state with
            {
                Watches = state.Watches.Where(watch => watch.Key != run.Key)
                    .Select(watch => watch.RunId is null && watch.Pipeline.Key == run.Pipeline.Key
                        ? watch with { DismissedRuns = new Dictionary<int, DateTimeOffset>(watch.DismissedRuns) { [run.Id] = run.QueuedAt } }
                        : watch).ToArray(),
            };
        }, cancellationToken, () => { if (pinKey is not null) ClearHealth(pinKey); });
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

    public async Task UpdateWatchAsync(string key, string branch, bool enabled, CancellationToken cancellationToken, RunCleanup? cleanup = null)
    {
        ArgumentNullException.ThrowIfNull(branch);
        cleanup?.Validate();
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
                Checkpoint = branchChanged || (cleanup?.NewerRun == NewerRunScope.SamePipeline &&
                    watch.Cleanup.NewerRun != NewerRunScope.SamePipeline && branch.Length > 0) ? null : watch.Checkpoint,
                Runs = branchChanged ? [] : watch.Runs,
                Cleanup = cleanup ?? watch.Cleanup,
                MissingBranches = branchChanged || cleanup is { HideDeletedBranches: false } ? [] : watch.MissingBranches,
                LatestStartedOnOtherBranch = branchChanged ? null : watch.LatestStartedOnOtherBranch,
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
            var branchChecks = new Dictionary<(string Organization, MissingBranch Branch), bool>();
            var branchErrors = new Dictionary<string, ProviderException>(StringComparer.OrdinalIgnoreCase);
            DateTimeOffset cutoff = RunVisibility.Cutoff(clock.GetUtcNow());
            bool changed = false;
            for (int index = 0; index < watches.Count; index++)
            {
                Watch watch = watches[index];
                RunSnapshot[] retainedRuns = watch.Runs.Where(run => run.QueuedAt >= cutoff).ToArray();
                RunSnapshot[] retainedNewer = watch.NewerRuns.Where(run => run.QueuedAt >= cutoff).ToArray();
                bool pruneDismissed = watch.DismissedRuns.Values.Any(queuedAt => queuedAt < cutoff);
                if ((watch.RunId is null && retainedRuns.Length != watch.Runs.Count) || retainedNewer.Length != watch.NewerRuns.Count || pruneDismissed)
                {
                    watch = watches[index] = watch with
                    {
                        Runs = watch.RunId is null ? retainedRuns : watch.Runs,
                        NewerRuns = retainedNewer,
                        DismissedRuns = pruneDismissed ? watch.DismissedRuns.Where(entry => entry.Value >= cutoff).ToDictionary() : watch.DismissedRuns,
                    };
                    changed = true;
                }
                if (!watch.Enabled || (watch.RunId is not null && watch.Runs.Count > 0 && retainedRuns.Length == 0))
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
                    var previousRuns = watch.Runs.ToDictionary(run => run.Id);
                    IReadOnlyList<RunSnapshot> newerRuns = watch.NewerRuns;
                    DateTimeOffset? newerRunsCheckedAt = watch.NewerRunsCheckedAt;
                    RunSnapshot? latestOther = watch.LatestStartedOnOtherBranch;
                    string? auxiliaryError = null;
                    if (watch.RunId is int runId)
                    {
                        RunSnapshot run = await GetDetailsAsync(watch.Pipeline, runId, details, cancellationToken);
                        snapshots.Add(run);
                        if (run.QueuedAt >= cutoff)
                        {
                            try
                            {
                                newerRuns = await FindNewerRunsAsync(watch, run, cutoff, cancellationToken);
                                newerRunsCheckedAt = now;
                            }
                            catch (ProviderException exception)
                            {
                                auxiliaryError = $"Could not check for newer runs: {exception.Message}";
                                RecordOrganizationRetry(watch, exception);
                            }
                        }
                    }
                    else
                    {
                        IReadOnlyList<RunSnapshot> summaries = await provider.ListRunsAsync(
                            watch.Pipeline, watch.Checkpoint is DateTimeOffset checkpoint && checkpoint.AddMinutes(-5) > cutoff
                                ? checkpoint.AddMinutes(-5) : cutoff, cancellationToken);
                        foreach (RunSnapshot summary in summaries)
                        {
                            if (summary.QueuedAt < cutoff || watch.DismissedRuns.ContainsKey(summary.Id))
                            {
                                continue;
                            }
                            if (!MatchesBranch(watch, summary))
                            {
                                if (summary.StartedAt is not null && (latestOther is null || RunVisibility.IsNewer(summary, latestOther)))
                                {
                                    latestOther = summary;
                                }
                                continue;
                            }
                            RunSnapshot? previous = previousRuns.GetValueOrDefault(summary.Id);
                            snapshots.Add(previous is { IsActive: false } && previous.Status == summary.Status && previous.FinishedAt == summary.FinishedAt
                                ? previous with { GitRepositoryId = summary.GitRepositoryId ?? previous.GitRepositoryId }
                                : await GetDetailsAsync(watch.Pipeline, summary.Id, details, cancellationToken));
                        }
                        var fetchedIds = snapshots.Select(run => run.Id).ToHashSet();
                        foreach (RunSnapshot active in watch.Runs.Where(run => run.IsActive &&
                            !watch.DismissedRuns.ContainsKey(run.Id) && !fetchedIds.Contains(run.Id)))
                        {
                            snapshots.Add(await GetDetailsAsync(watch.Pipeline, active.Id, details, cancellationToken));
                        }
                    }

                    foreach (RunSnapshot run in snapshots.Where(run => run.QueuedAt >= cutoff))
                    {
                        foreach (MonitorEvent notification in GetEvents(watch.Checkpoint, previousRuns.GetValueOrDefault(run.Id), run))
                        {
                            if (notified.Add(notification.Key))
                            {
                                notifications.Add(notification);
                            }
                        }
                    }
                    RunSnapshot[] retained = snapshots.Concat(watch.Runs)
                        .DistinctBy(run => run.Key).OrderByDescending(run => run.QueuedAt).ThenByDescending(run => run.Id).ToArray();
                    IReadOnlyList<MissingBranch> missingBranches = [];
                    if (watch.RunId is null && watch.Cleanup.HideDeletedBranches)
                    {
                        (missingBranches, auxiliaryError) = await FindMissingBranchesAsync(watch, retained, branchChecks, branchErrors, cancellationToken);
                    }
                    watches[index] = watch with
                    {
                        Checkpoint = now,
                        Runs = retained,
                        NewerRuns = newerRuns,
                        NewerRunsCheckedAt = newerRunsCheckedAt,
                        MissingBranches = missingBranches,
                        LatestStartedOnOtherBranch = latestOther?.QueuedAt >= cutoff ? latestOther : null,
                    };
                    int interval = retained.Any(run => run.QueuedAt >= cutoff && run.IsActive && !watch.DismissedRuns.ContainsKey(run.Id))
                        ? State.Preferences.ActivePollSeconds : State.Preferences.IdlePollSeconds;
                    _health[watch.Key] = new(watch.Key, now, auxiliaryError, clock.GetUtcNow().AddSeconds(interval));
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
                watch.Enabled ? clock.GetUtcNow() : DateTimeOffset.MaxValue)).ToArray(), notifications, clock.GetUtcNow());

    private async Task<IReadOnlyList<RunSnapshot>> FindNewerRunsAsync(Watch watch, RunSnapshot run, DateTimeOffset cutoff,
        CancellationToken cancellationToken)
    {
        DateTimeOffset since = watch.NewerRunsCheckedAt?.AddMinutes(-5) ?? run.QueuedAt.AddTicks(-1);
        IReadOnlyList<RunSnapshot> candidates = await provider.ListRunsAsync(watch.Pipeline, since > cutoff ? since : cutoff, cancellationToken);
        return candidates.Concat(watch.NewerRuns)
            .Where(candidate => candidate.QueuedAt >= cutoff && candidate.Branch == run.Branch && RunVisibility.IsNewer(candidate, run))
            .DistinctBy(candidate => candidate.Key).Where(candidate => candidate.StartedAt is not null)
            .OrderByDescending(candidate => candidate.QueuedAt).ThenByDescending(candidate => candidate.Id).ToArray();
    }

    private async Task<(IReadOnlyList<MissingBranch>, string?)> FindMissingBranchesAsync(Watch watch, IReadOnlyList<RunSnapshot> runs,
        Dictionary<(string Organization, MissingBranch Branch), bool> branchChecks, Dictionary<string, ProviderException> branchErrors,
        CancellationToken cancellationToken)
    {
        var missing = new List<MissingBranch>();
        string? error = null;
        foreach (MissingBranch branch in runs
            .Where(run => run.GitRepositoryId.HasValue && run.Branch.StartsWith("refs/heads/", StringComparison.Ordinal))
            .Select(run => new MissingBranch(run.GitRepositoryId.GetValueOrDefault(), run.Branch)).Distinct())
        {
            var key = (watch.Pipeline.Organization, branch);
            try
            {
                if (!branchChecks.TryGetValue(key, out bool exists))
                {
                    if (branchErrors.TryGetValue(watch.Pipeline.Organization, out ProviderException? previousError))
                    {
                        error = previousError.Message;
                        continue;
                    }
                    exists = await provider.BranchExistsAsync(watch.Pipeline, branch.RepositoryId, branch.Name, cancellationToken);
                    branchChecks.Add(key, exists);
                }
                if (!exists)
                {
                    missing.Add(branch);
                }
            }
            catch (ProviderException exception)
            {
                error = exception.Message;
                branchErrors[watch.Pipeline.Organization] = exception;
                RecordOrganizationRetry(watch, exception);
            }
        }
        return (missing, error is null ? null : $"Could not check Git branches: {error}");
    }

    private void RecordOrganizationRetry(Watch watch, ProviderException exception)
    {
        if (exception.RetryAfter is TimeSpan retryAfter)
        {
            _organizationRetry[watch.Pipeline.Organization] = clock.GetUtcNow().Add(retryAfter);
        }
    }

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

    private static IEnumerable<MonitorEvent> GetEvents(DateTimeOffset? lastCheckpoint, RunSnapshot? previous, RunSnapshot run)
    {
        if (lastCheckpoint is not DateTimeOffset checkpoint)
        {
            yield break;
        }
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
