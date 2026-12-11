namespace PipelineMonitor.Desktop.ViewModels;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Data;
using PipelineMonitor.Core;
using PipelineMonitor.AzureDevOps;
using PipelineMonitor.Desktop.Notifications;

public sealed class MonitorViewModel : ObservableObject
{
    private readonly IWindowsNotificationService _windowsNotifications;
    private string _searchText = string.Empty;
    private string _filter = "All pipelines";
    private PipelineViewModel? _selectedPipeline;
    private StageViewModel? _selectedStage;
    private bool _detailsOpen;
    private bool _isCompact;
    private bool _isDarkTheme = true;
    private bool _alwaysOnTop;
    private bool _showInTaskbar = true;
    private bool _showHoverButton = true;
    private double _opacityPercent = 100;
    private bool _hasWindowFocus;
    private bool _hoverRevealed;
    private string _notificationChannel = "Windows notification";
    private string _notification = string.Empty;
    private string _notificationStatus = string.Empty;
    private IReadOnlyList<PipelineViewModel> _visiblePipelines;
    private bool _ready;
    private Task _refreshTask = Task.CompletedTask;
    private int _pendingAdditions;
    private string _monitorStatus = "Loading monitoring settings...";
    private MonitorState? _renderedState;
    private string _renderedHealth = string.Empty;
    private int _activePollSeconds = 15;
    private int _idlePollSeconds = 60;
    private readonly Queue<string> _popupQueue = new();

    public MonitorViewModel(IWindowsNotificationService windowsNotifications, MonitorEngine? engine = null,
        IPipelineProvider? provider = null, ICredentialStore? credentials = null)
    {
        Engine = engine;
        Provider = provider;
        Credentials = credentials;
        _windowsNotifications = windowsNotifications ?? throw new ArgumentNullException(nameof(windowsNotifications));
        _windowsNotifications.DeliveryFailed += ReportNotificationFailure;
        Pipelines = IsDemo ? MockPipelines.Create().Take(6).ToList() : [];
        _visiblePipelines = Pipelines.ToList();
        GroupedPipelines = CreateGroupedView();
        _selectedPipeline = Pipelines.FirstOrDefault();
        _selectedStage = _selectedPipeline?.Stages.LastOrDefault();
        SelectStageCommand = new DelegateCommand(SelectStage);
        CloseDetailsCommand = new DelegateCommand(_ => DetailsOpen = false);
        PreviewNotificationCommand = new DelegateCommand(_ => ShowNotification("Test notification", "Pipeline Monitor notifications are enabled. This is a test, not a pipeline event."));
        DismissNotificationCommand = new DelegateCommand(_ =>
            Notification = _popupQueue.TryDequeue(out string? next) ? next : string.Empty);
        CompleteRunCommand = new DelegateCommand(_ => CompleteRun());
        ResetDemoCommand = new DelegateCommand(_ => ResetDemo());
    }

    public MonitorEngine? Engine { get; }
    public IPipelineProvider? Provider { get; }
    public ICredentialStore? Credentials { get; }
    public string ConnectionOrganization { get; set; } = string.Empty;
    public string ConnectionProject { get; set; } = string.Empty;
    public bool IsDemo => Engine is null;
    public bool IsLive => !IsDemo;
    public string ModeLabel => IsDemo ? "MOCK" : "DEVOPS";
    public string MonitorStatus
    {
        get => IsDemo ? "Mock data / no DevOps connection" : _monitorStatus;
        private set => SetProperty(ref _monitorStatus, value);
    }
    public int ActivePollSeconds { get => _activePollSeconds; set => SetProperty(ref _activePollSeconds, value); }
    public int IdlePollSeconds { get => _idlePollSeconds; set => SetProperty(ref _idlePollSeconds, value); }
    public bool IsAddingSelection => _pendingAdditions != 0;

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (IsDemo || _ready)
        {
            return;
        }
        try
        {
            await Engine!.InitializeAsync(cancellationToken);
            MonitorPreferences preferences = Engine.State.Preferences;
            ConnectionOrganization = Engine.State.Watches.FirstOrDefault()?.Pipeline.Organization ?? string.Empty;
            ConnectionProject = Engine.State.Watches.FirstOrDefault()?.Pipeline.Project ?? string.Empty;
            IsDarkTheme = preferences.DarkTheme;
            ShowInTaskbar = preferences.ShowInTaskbar;
            ShowHoverButton = preferences.ShowHoverButton;
            HoverButtonLeft = preferences.HoverButtonLeft;
            HoverButtonTop = preferences.HoverButtonTop;
            AlwaysOnTop = preferences.AlwaysOnTop;
            OpacityPercent = preferences.OpacityPercent;
            NotificationChannel = preferences.NotificationChannel;
            ActivePollSeconds = preferences.ActivePollSeconds;
            IdlePollSeconds = preferences.IdlePollSeconds;
            _ready = true;
            await RefreshAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            ReportBackendError(exception.Message);
        }
    }

    public async Task AddSelectionAsync(Watch selection, CancellationToken cancellationToken)
    {
        _pendingAdditions++;
        OnPropertyChanged(nameof(IsAddingSelection));
        try
        {
            MonitorEngine engine = Engine ?? throw new InvalidOperationException("Adding a pipeline requires live mode.");
            await Task.Run(() => engine.AddAsync(selection, cancellationToken), cancellationToken);
            ConnectionOrganization = selection.Pipeline.Organization;
            ConnectionProject = selection.Pipeline.Project;
            await _refreshTask;
            await RefreshAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            ReportBackendError($"Could not add {selection.Pipeline.Name}: {exception.Message}");
        }
        finally
        {
            _pendingAdditions--;
            OnPropertyChanged(nameof(IsAddingSelection));
        }
    }

    public Task RefreshAsync(CancellationToken cancellationToken) =>
        !_ready || !_refreshTask.IsCompleted || Engine is null
            ? _refreshTask : _refreshTask = RefreshCoreAsync(Engine, cancellationToken);

    private async Task RefreshCoreAsync(MonitorEngine engine, CancellationToken cancellationToken)
    {
        try
        {
            MonitorUpdate update = await Task.Run(() => engine.PollAsync(cancellationToken), cancellationToken);
            string signature = string.Join("|", update.Health);
            if (ReferenceEquals(update.State, engine.State) &&
                (!ReferenceEquals(_renderedState, update.State) || signature != _renderedHealth ||
                    Pipelines.Any(row => row.RunId > 0 && row.QueuedAt < RunVisibility.Cutoff(update.ObservedAt))))
            {
                ApplyUpdate(update);
                _renderedState = update.State;
                _renderedHealth = signature;
            }
            foreach (MonitorEvent notification in update.Events)
            {
                ShowNotification(notification.Title, notification.Message);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            ReportBackendError(exception.Message);
        }
    }

    public async Task SavePreferencesAsync(CancellationToken cancellationToken)
    {
        if (Engine is not null)
        {
            await Engine.SavePreferencesAsync(new MonitorPreferences
            {
                DarkTheme = IsDarkTheme, AlwaysOnTop = AlwaysOnTop, ShowInTaskbar = ShowInTaskbar,
                OpacityPercent = OpacityPercent, NotificationChannel = NotificationChannel,
                ActivePollSeconds = ActivePollSeconds, IdlePollSeconds = IdlePollSeconds,
                ShowHoverButton = ShowHoverButton, HoverButtonLeft = HoverButtonLeft, HoverButtonTop = HoverButtonTop,
            }, cancellationToken);
        }
    }

    public async Task SaveAlwaysOnTopAsync(CancellationToken cancellationToken)
    {
        if (Engine is not null)
        {
            await Engine.SetAlwaysOnTopAsync(AlwaysOnTop, cancellationToken);
        }

    }

    public double? HoverButtonLeft { get; private set; }
    public double? HoverButtonTop { get; private set; }

    public async Task SaveHoverButtonPositionAsync(double left, double top, CancellationToken cancellationToken)
    {
        if (Engine is not null)
        {
            await Engine.SaveHoverButtonPositionAsync(left, top, cancellationToken);
        }
        HoverButtonLeft = left;
        HoverButtonTop = top;
    }

    public void ReportBackendError(string message)
    {
        Trace.TraceError(message);
        MonitorStatus = message;
    }

    public async Task ReloadSelectionsAsync(CancellationToken cancellationToken)
    {
        if (Engine is not null)
        {
            MonitorUpdate update = await Engine.GetSnapshotAsync(cancellationToken);
            ApplyUpdate(update);
            _renderedState = update.State;
            _renderedHealth = string.Join("|", update.Health);
        }
    }

    public async Task RemovePipelineAsync(string pipelineKey, CancellationToken cancellationToken)
    {
        if (Engine is not null)
        {
            await Engine.RemovePipelineAsync(pipelineKey, cancellationToken);
            await ReloadSelectionsAsync(cancellationToken);
        }
        else
        {
            if (Pipelines.RemoveAll(pipeline => pipeline.PipelineKey == pipelineKey) == 0)
            {
                throw new ArgumentException("This sample pipeline is no longer monitored.");
            }
            RefreshList();
        }
    }

    public async Task RemoveSelectionAsync(string watchKey, CancellationToken cancellationToken)
    {
        if (Engine is not null)
        {
            await Engine.RemoveAsync(watchKey, cancellationToken);
            await ReloadSelectionsAsync(cancellationToken);
        }
        else
        {
            await RemovePipelineAsync(watchKey, cancellationToken);
        }
    }

    public async Task DismissRunAsync(PipelineViewModel run, CancellationToken cancellationToken)
    {
        MonitorEngine engine = Engine ?? throw new InvalidOperationException("Removing a run requires live mode.");
        await Task.Run(() => engine.DismissRunAsync(run.WatchKey, run.RunId, cancellationToken), cancellationToken);
        await ReloadSelectionsAsync(cancellationToken);
    }

    public IReadOnlyList<ManagedPipeline> GetManagementEntries() => Engine is null
        ? Pipelines.Select(pipeline => new ManagedPipeline(pipeline.PipelineKey, pipeline.Name, pipeline.Project,
            pipeline.TrackingLabel, "", true, false)).ToArray()
        : Engine.State.Watches.Select(watch => new ManagedPipeline(watch.Key, watch.Pipeline.Name,
            $"{watch.Pipeline.Organization} / {watch.Pipeline.Project}",
            watch.RunId is int runId ? $"Run #{runId} only" : "Pipeline and future runs",
            watch.Branch, watch.Enabled, watch.RunId is null, watch.Cleanup)).ToArray();

    public async Task FollowNewerRunAsync(string watchKey, int runId, bool replace, CancellationToken cancellationToken)
    {
        MonitorEngine engine = Engine ?? throw new InvalidOperationException("Following a run requires live mode.");
        await engine.FollowNewerRunAsync(watchKey, runId, replace, cancellationToken);
        await ReloadSelectionsAsync(cancellationToken);
    }

    public async Task SetVisibleRunLimitAsync(string watchKey, int? limit, CancellationToken cancellationToken)
    {
        MonitorEngine engine = Engine ?? throw new InvalidOperationException("Changing a run limit requires live mode.");
        await Task.Run(() => engine.SetVisibleRunLimitAsync(watchKey, limit, cancellationToken), cancellationToken);
        await ReloadSelectionsAsync(cancellationToken);
    }

    private void ApplyUpdate(MonitorUpdate update)
    {
        string? selection = SelectedPipeline?.Key;
        string? stageKey = SelectedStage?.Key;
        bool details = DetailsOpen;
        var arrivals = Pipelines.Where(row => row.ArrivalAnimationStartedAt.HasValue)
            .ToDictionary(row => row.Key, row => row.ArrivalAnimationStartedAt);
        var expanded = Pipelines.GroupBy(row => row.PipelineKey).ToDictionary(group => group.Key, group => group.First().Group.IsExpanded);
        var groups = update.State.Watches.GroupBy(watch => watch.Pipeline.Key).ToDictionary(group => group.Key, group =>
        {
            Watch first = group.First();
            Watch? pipelineWatch = group.FirstOrDefault(watch => watch.RunId is null);
            return new PipelineGroupViewModel(group.Key, first.Pipeline.Name, $"{first.Pipeline.Organization} / {first.Pipeline.Project}")
            {
                IsExpanded = expanded.GetValueOrDefault(group.Key, true),
                PipelineWatchKey = pipelineWatch?.Key,
                CanLimitRuns = pipelineWatch is not null,
                VisibleRunLimit = pipelineWatch?.VisibleRunLimit,
                ScopeLabel = pipelineWatch is null ? "Pinned runs"
                    : $"Following pipeline{(pipelineWatch.Branch.Length == 0 ? "" : $" / {pipelineWatch.Branch}")}{(pipelineWatch.Enabled ? "" : " (paused)")}",
            };
        });
        var pins = update.State.Watches.Where(watch => watch.RunId is not null).ToDictionary(watch => $"{watch.Pipeline.Key}/{watch.RunId}");
        var previousSets = _renderedState?.Watches.Where(watch => watch.RunId is null).ToDictionary(watch => watch.Key);
        var rows = new List<PipelineViewModel>();
        foreach (Watch watch in update.State.Watches.OrderByDescending(watch => watch.Enabled))
        {
            WatchHealth? health = update.Health.FirstOrDefault(item => item.Key == watch.Key);
            IReadOnlyList<RunSnapshot> shown = RunVisibility.VisibleRuns(watch, update.ObservedAt);
            if (shown.Count == 0 && (watch.RunId is null || watch.Runs.Count == 0))
            {
                rows.Add(new PipelineViewModel(watch.Pipeline.DefinitionId, watch.Pipeline.Name,
                    $"{watch.Pipeline.Organization} / {watch.Pipeline.Project}", watch.Branch, watch.Runs.Count == 0 ? "No run yet" : "No visible runs",
                    RunState.Unknown, TimeSpan.Zero, [])
                {
                    Key = watch.Key, PipelineKey = watch.Pipeline.Key, WatchKey = watch.Key, IsStale = health?.Error is not null,
                    IsPaused = !watch.Enabled,
                    PinnedWatchKey = watch.RunId is not null ? watch.Key : null,
                    SyncStatus = !watch.Enabled ? "Monitoring paused. Resume in Manage pipelines." : health?.Error ?? "No run matches this selection and its cleanup rules.",
                    BrowserLink = AzureDevOpsLink.BrowserUri(watch.Pipeline.Organization, watch.Pipeline.Project, watch.Pipeline.DefinitionId, watch.RunId),
                });
            }
            Watch? previous = previousSets?.GetValueOrDefault(watch.Key);
            var knownRuns = previous?.Runs.Select(run => run.Key).ToHashSet();
            foreach (RunSnapshot run in shown)
            {
                PipelineViewModel row = PipelineViewModel.FromSnapshot(run, watch, health, update.ObservedAt);
                row.AnimateArrival = previous?.Checkpoint is not null && knownRuns?.Contains(run.Key) == false;
                rows.Add(row);
            }
        }
        Pipelines = rows.DistinctBy(row => row.Key)
            .OrderBy(row => groups[row.PipelineKey].Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.PipelineKey, StringComparer.Ordinal)
            .ThenByDescending(row => row.QueuedAt).ThenByDescending(row => row.RunId).ToList();
        foreach (PipelineViewModel row in Pipelines)
        {
            row.ArrivalAnimationStartedAt = arrivals.GetValueOrDefault(row.Key);
            row.Group = groups[row.PipelineKey];
            if (pins.TryGetValue(row.Key, out Watch? pin))
            {
                row.PinnedWatchKey = pin.Key;
                row.NewerRuns = pin.NewerRuns.Where(run => run.QueuedAt >= RunVisibility.Cutoff(update.ObservedAt)).ToArray();
            }
            row.TrackingLabel = row.IsPinned ? $"Pinned run{(row.Group.FollowsPipeline ? " / also following pipeline" : "")}" : row.Group.ScopeLabel;
        }
        RefreshList();
        SelectedPipeline = Pipelines.FirstOrDefault(row => row.Key == selection && VisiblePipelines.Contains(row)) ?? VisiblePipelines.FirstOrDefault();
        SelectedStage = SelectedPipeline?.Stages.FirstOrDefault(stage => stage.Key == stageKey) ?? SelectedStage;
        DetailsOpen = details && SelectedStage is not null;
        WatchHealth[] errors = update.Health.Where(health => health.Error is not null).ToArray();
        MonitorStatus = errors.Length > 0 ? $"{errors.Length} connection issue(s): {errors[0].Error}"
            : update.State.Watches.Count == 0 ? "Add a connection in Preferences, then add a pipeline."
            : $"Monitoring {update.State.Watches.Count(watch => watch.Enabled)}/{update.State.Watches.Count} selection(s) / polling {ActivePollSeconds}s active, {IdlePollSeconds}s idle";
    }

    private List<PipelineViewModel> Pipelines { get; set; }
    public IReadOnlyList<PipelineViewModel> VisiblePipelines => _visiblePipelines;
    public ICollectionView GroupedPipelines { get; private set; }
    public IReadOnlyList<string> Filters { get; } = ["All pipelines", "Running", "Needs attention"];
    public IReadOnlyList<string> NotificationChannels { get; } = ["In-app popup", "Windows notification"];
    public ICommand SelectStageCommand { get; }
    public ICommand CloseDetailsCommand { get; }
    public ICommand PreviewNotificationCommand { get; }
    public ICommand DismissNotificationCommand { get; }
    public ICommand CompleteRunCommand { get; }
    public ICommand ResetDemoCommand { get; }
    public int RunningCount => Pipelines.Count(pipeline => pipeline.State == RunState.Running);
    public int AttentionCount => Pipelines.Count(pipeline => pipeline.State is RunState.Failed or RunState.WaitingForApproval or RunState.SucceededWithIssues || pipeline.IsStale);
    public int HealthyCount => Pipelines.Count(pipeline => pipeline.State == RunState.Succeeded);
    public string ResultLabel => $"{VisiblePipelines.Count} of {Pipelines.Count} {(IsDemo ? "pipelines" : "runs")}";
    public bool HasResults => VisiblePipelines.Count != 0;
    public bool HasSelection => SelectedPipeline is not null;

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                RefreshList();
            }
        }
    }

    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                RefreshList();
            }
        }
    }

    public PipelineViewModel? SelectedPipeline
    {
        get => _selectedPipeline;
        set
        {
            if (SetProperty(ref _selectedPipeline, value))
            {
                SelectedStage = value?.Stages.FirstOrDefault(stage => stage.State is RunState.Running or RunState.Failed or RunState.WaitingForApproval)
                    ?? value?.Stages.FirstOrDefault();
                OnPropertyChanged(nameof(HasSelection));
                if (value is null)
                {
                    DetailsOpen = false;
                }
            }
        }
    }

    public StageViewModel? SelectedStage
    {
        get => _selectedStage;
        private set => SetProperty(ref _selectedStage, value);
    }

    public bool DetailsOpen
    {
        get => _detailsOpen;
        private set
        {
            if (SetProperty(ref _detailsOpen, value))
            {
                OnPropertyChanged(nameof(ShowDetails));
            }
        }
    }

    public bool IsCompact
    {
        get => _isCompact;
        private set
        {
            if (SetProperty(ref _isCompact, value))
            {
                OnPropertyChanged(nameof(ShowDetails));
            }
        }
    }

    public bool ShowDetails => DetailsOpen && !IsCompact;

    public void UpdateViewport(double width, double height) => IsCompact = width < 600;

    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        set => SetProperty(ref _isDarkTheme, value);
    }

    public bool AlwaysOnTop
    {
        get => _alwaysOnTop;
        set
        {
            if (SetProperty(ref _alwaysOnTop, value))
            {
                OnPropertyChanged(nameof(IsPassiveOverlay));
            }
        }
    }

    public bool ShowInTaskbar
    {
        get => _showInTaskbar;
        set => SetProperty(ref _showInTaskbar, value);
    }

    public bool ShowHoverButton
    {
        get => _showHoverButton;
        set => SetProperty(ref _showHoverButton, value);
    }

    public double OpacityPercent
    {
        get => _opacityPercent;
        set
        {
            if (SetProperty(ref _opacityPercent, Math.Clamp(value, 20, 100)))
            {
                OnPropertyChanged(nameof(WindowOpacity));
                OnPropertyChanged(nameof(TargetOpacity));
            }
        }
    }

    public double WindowOpacity => OpacityPercent / 100;

    public bool IsInteractive => _hasWindowFocus || _hoverRevealed;
    public bool IsPassiveOverlay => AlwaysOnTop && !IsInteractive;
    public double TargetOpacity => IsInteractive ? 1 : WindowOpacity;

    public void UpdateWindowInteraction(bool hasFocus, bool isPointerOverWindow, bool isPointerOverActivationButton = false)
    {
        double previousTarget = TargetOpacity;
        bool wasInteractive = IsInteractive;
        _hasWindowFocus = hasFocus;
        _hoverRevealed = isPointerOverWindow && (_hoverRevealed || (ShowHoverButton && isPointerOverActivationButton));
        if (wasInteractive != IsInteractive)
        {
            OnPropertyChanged(nameof(IsInteractive));
            OnPropertyChanged(nameof(IsPassiveOverlay));
        }
        if (previousTarget != TargetOpacity)
        {
            OnPropertyChanged(nameof(TargetOpacity));
        }
    }

    public string NotificationChannel
    {
        get => _notificationChannel;
        set => SetProperty(ref _notificationChannel, value);
    }

    public string Notification
    {
        get => _notification;
        private set
        {
            if (SetProperty(ref _notification, value))
            {
                OnPropertyChanged(nameof(HasNotification));
            }
        }
    }

    public bool HasNotification => Notification.Length > 0;

    public string NotificationStatus
    {
        get => _notificationStatus;
        private set => SetProperty(ref _notificationStatus, value);
    }

    public void ReportNotificationFailure(string message)
    {
        Trace.TraceError(message);
        NotificationStatus = message;
        Notification = $"Notification error\n{message}";
    }

    public void Tick(TimeSpan delta)
    {
        foreach (PipelineViewModel pipeline in Pipelines)
        {
            pipeline.Tick(delta);
        }
    }

    public string AddSample(PipelineViewModel sample, bool onlyThisRun)
    {
        EnsureDemoMode();
        if (Pipelines.Any(pipeline => pipeline.Id == sample.Id))
        {
            return $"{sample.Name} is already monitored. Its sample run is included; no duplicate was added.";
        }

        sample.TrackingLabel = onlyThisRun ? "Following this run only" : "Following pipeline";
        sample.PinnedWatchKey = onlyThisRun ? sample.PipelineKey : null;
        sample.Group = new(sample.PipelineKey, sample.Name, sample.Project)
        {
            PipelineWatchKey = onlyThisRun ? null : sample.PipelineKey,
            ScopeLabel = onlyThisRun ? "Pinned runs" : "Following pipeline",
        };
        Pipelines.Add(sample);
        SearchText = string.Empty;
        Filter = "All pipelines";
        RefreshList();
        SelectedPipeline = sample;
        return $"{sample.Name} added. {sample.TrackingLabel}.";
    }

    private void SelectStage(object? parameter)
    {
        if (parameter is not StageViewModel stage)
        {
            throw new ArgumentException("Select a stage from the demo.", nameof(parameter));
        }

        SelectedPipeline = Pipelines.Single(pipeline => pipeline.Stages.Contains(stage));
        SelectedStage = stage;
        DetailsOpen = true;
    }

    private void CompleteRun()
    {
        EnsureDemoMode();
        PipelineViewModel? pipeline = Pipelines.FirstOrDefault(pipeline => pipeline.State == RunState.Running);
        if (pipeline is null)
        {
            ShowNotification("Demo", "No running sample remains. Use Reset demo to start again.");
            return;
        }

        pipeline.CompleteDemoRun();
        RefreshList();
        ShowNotification("Run completed", $"{pipeline.Name} finished successfully. Simulated data only.");
    }

    private void ResetDemo()
    {
        EnsureDemoMode();
        _popupQueue.Clear();
        Pipelines = MockPipelines.Create().Take(6).ToList();
        Notification = string.Empty;
        SearchText = string.Empty;
        Filter = "All pipelines";
        RefreshList();
        SelectedPipeline = Pipelines[0];
        SelectedStage = Pipelines[0].Stages[^1];
        DetailsOpen = false;
    }

    private void EnsureDemoMode()
    {
        if (!IsDemo)
        {
            throw new InvalidOperationException("Demo actions are unavailable in live monitoring mode.");
        }
    }

    private void ShowNotification(string title, string body)
    {
        if (NotificationChannel == "Windows notification")
        {
            try
            {
                _windowsNotifications.Show(title, body);
                NotificationStatus = "Sent to Windows. Banner visibility depends on Windows notification and Do not disturb settings.";
            }
            catch (Exception exception) when (exception is COMException or InvalidOperationException or UnauthorizedAccessException)
            {
                ReportNotificationFailure(exception.Message);
            }
        }
        else
        {
            string text = $"{title}\n{body}\nIn-app popup";
            if (HasNotification)
            {
                _popupQueue.Enqueue(text);
            }
            else
            {
                Notification = text;
            }
            NotificationStatus = _popupQueue.Count == 0
                ? "Shown inside the monitor window."
                : $"{_popupQueue.Count} additional notification(s) queued. Dismiss the current popup to view the next.";
        }
    }

    private void RefreshList()
    {
        PipelineViewModel? selection = SelectedPipeline;
        _visiblePipelines = Pipelines.Where(pipeline =>
            (Filter != "Running" || pipeline.State == RunState.Running)
            && (Filter != "Needs attention" || pipeline.State is RunState.Failed or RunState.WaitingForApproval or RunState.SucceededWithIssues || pipeline.IsStale)
            && $"{pipeline.Name} {pipeline.Project} {pipeline.Branch}".Contains(SearchText, StringComparison.OrdinalIgnoreCase)).ToList();
        OnPropertyChanged(nameof(VisiblePipelines));
        GroupedPipelines = CreateGroupedView();
        OnPropertyChanged(nameof(GroupedPipelines));
        OnPropertyChanged(nameof(ResultLabel));
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(AttentionCount));
        OnPropertyChanged(nameof(HealthyCount));
        SelectedPipeline = selection is not null && VisiblePipelines.Contains(selection)
            ? selection
            : VisiblePipelines.FirstOrDefault();
    }

    private ICollectionView CreateGroupedView()
    {
        var view = new ListCollectionView(_visiblePipelines.ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(PipelineViewModel.Group)));
        return view;
    }
}
