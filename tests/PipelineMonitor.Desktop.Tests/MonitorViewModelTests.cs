namespace PipelineMonitor.Desktop.Tests;

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PipelineMonitor.Core;
using PipelineMonitor.Desktop.ViewModels;
using Xunit;

public sealed class MonitorViewModelTests
{
    [Fact]
    public async Task DismissRun_ShouldHideOnlyTheSelectedTerminalRun_AndFillTheSetLimit()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        var provider = new FakePipelineProvider
        {
            Runs = [
                FakePipelineProvider.Run(102, PipelineStatus.Succeeded) with { FinishedAt = clock.Now },
                FakePipelineProvider.Run(101, PipelineStatus.Cancelled) with { FinishedAt = clock.Now },
                FakePipelineProvider.Run(100),
            ],
        };
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(provider, store, clock);
        await engine.InitializeAsync(cancellation);
        var watch = new Watch(FakePipelineProvider.Pipeline) { VisibleRunLimit = 2 };
        await engine.AddAsync(watch, cancellation);
        await engine.AddAsync(new(watch.Pipeline, 102), cancellation);
        var model = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        await model.InitializeAsync(cancellation);
        PipelineViewModel succeeded = model.VisiblePipelines.Single(row => row.RunId == 102);
        Assert.True(succeeded.CanDismiss);
        Assert.True(succeeded.IsPinned);
        Assert.True(model.VisiblePipelines.Single(row => row.RunId == 101).CanDismiss);

        await model.DismissRunAsync(succeeded, cancellation);
        Assert.Equal(new[] { 101, 100 }, model.VisiblePipelines.Select(row => row.RunId));
        Assert.Equal(watch.Key, Assert.Single(store.State.Watches).Key);
        PipelineViewModel running = model.VisiblePipelines.Single(row => row.RunId == 100);
        Assert.True(running.HasRun);
        Assert.False(running.CanDismiss);
        await Assert.ThrowsAsync<ArgumentException>(() => model.DismissRunAsync(running, cancellation));

        using var restarted = new MonitorEngine(provider, store, clock);
        var restored = new MonitorViewModel(new RecordingWindowsNotifications(), restarted, provider);
        await restored.InitializeAsync(cancellation);
        Assert.Equal(new[] { 101, 100 }, restored.VisiblePipelines.Select(row => row.RunId));
        await restored.DismissRunAsync(restored.VisiblePipelines.Single(row => row.RunId == 101), cancellation);
        Assert.Equal(100, Assert.Single(restored.VisiblePipelines).RunId);
    }

    [Theory]
    [InlineData(PipelineStatus.Failed)]
    [InlineData(PipelineStatus.SucceededWithIssues)]
    public async Task DismissRun_ShouldStopPollingEvenIfTheRunIsRetried(PipelineStatus status)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        var provider = new FakePipelineProvider
        {
            Runs = [FakePipelineProvider.Run(status: status) with { FinishedAt = clock.Now }],
        };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), clock);
        await engine.InitializeAsync(cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), cancellation);
        var model = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        await model.InitializeAsync(cancellation);
        PipelineViewModel completed = Assert.Single(model.VisiblePipelines);
        Assert.True(completed.CanDismiss);
        await model.DismissRunAsync(completed, cancellation);

        provider.Runs = [FakePipelineProvider.Run(), FakePipelineProvider.Run(101)];
        int detailCalls = provider.DetailCalls;
        clock.Advance();
        await model.RefreshAsync(cancellation);

        Assert.Equal(101, Assert.Single(model.VisiblePipelines).RunId);
        Assert.Equal(detailCalls + 1, provider.DetailCalls);
    }

    [Fact]
    public async Task RunLimit_ShouldShowNewestEligibleRuns_WithoutHidingAnIndependentPin()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        var provider = new FakePipelineProvider
        {
            Runs = [
                FakePipelineProvider.Run(104, PipelineStatus.Succeeded) with { QueuedAt = clock.Now.AddMinutes(-5), FinishedAt = clock.Now },
                FakePipelineProvider.Run(103) with { QueuedAt = clock.Now.AddMinutes(-10) },
                FakePipelineProvider.Run(102) with { QueuedAt = clock.Now.AddMinutes(-10) },
                FakePipelineProvider.Run(101) with { QueuedAt = clock.Now.AddMinutes(-20) },
                FakePipelineProvider.Run(100) with { QueuedAt = clock.Now.AddMinutes(-30) },
            ],
        };
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(provider, store, clock);
        await engine.InitializeAsync(cancellation);
        var watch = new Watch(FakePipelineProvider.Pipeline) { Cleanup = new(PipelineStatus.Succeeded, NewerRunScope.None) };
        await engine.AddAsync(watch, cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline, 100), cancellation);
        var model = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        await model.InitializeAsync(cancellation);
        int listCalls = provider.ListCalls;

        await model.SetVisibleRunLimitAsync(watch.Key, 2, cancellation);
        Assert.Equal(new[] { 103, 102, 100 }, model.VisiblePipelines.Select(row => row.RunId));
        Assert.Equal("Latest 2", model.VisiblePipelines[0].Group.RunLimitLabel);
        Assert.Equal(2, store.State.Watches.Single(item => item.Key == watch.Key).VisibleRunLimit);
        Assert.Equal(listCalls, provider.ListCalls);
        await Assert.ThrowsAsync<ArgumentException>(() => model.SetVisibleRunLimitAsync(watch.Key, 0, cancellation));

        await model.SetVisibleRunLimitAsync(watch.Key, null, cancellation);
        Assert.Equal(new[] { 103, 102, 101, 100 }, model.VisiblePipelines.Select(row => row.RunId));
        Assert.Equal(listCalls, provider.ListCalls);
    }

    [Fact]
    public async Task AddSelection_ShouldShowProgressUntilSlowFirstSyncUpdatesTheOverview()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var provider = new FakePipelineProvider
        {
            Runs = [FakePipelineProvider.Run()],
            ListStarted = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ListGate = new(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(provider, store, new TestClock());
        var model = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        await model.InitializeAsync(cancellation);
        var dialog = new AddDevOpsPipelineViewModel(model, "commerce");
        await dialog.SearchAsync(false, cancellation);
        var selection = dialog.GetSelection();
        Assert.Empty(store.State.Watches);

        Task addition = model.AddSelectionAsync(selection, cancellation);
        try
        {
            await provider.ListStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
            Assert.False(addition.IsCompleted);
            Assert.True(model.IsAddingSelection);
            Assert.Equal(selection.Key, Assert.Single(store.State.Watches).Key);
            Assert.Empty(model.VisiblePipelines);
        }
        finally
        {
            provider.ListGate.TrySetResult();
            await addition;
        }
        Assert.False(model.IsAddingSelection);
        Assert.Equal(100, Assert.Single(model.VisiblePipelines).RunId);
    }

    [Fact]
    public async Task AddSelection_ShouldReportSaveFailureInStatusBarAndClearProgress()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var provider = new FakePipelineProvider();
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(provider, store, new TestClock());
        var model = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        await model.InitializeAsync(cancellation);
        store.SaveFailure = new IOException("Disk unavailable");

        await model.AddSelectionAsync(new(FakePipelineProvider.Pipeline), cancellation);

        Assert.False(model.IsAddingSelection);
        Assert.Contains("Disk unavailable", model.MonitorStatus);
        Assert.Empty(model.VisiblePipelines);
        Assert.Empty(store.State.Watches);
        Assert.Equal(0, provider.ListCalls);
    }

    [Fact]
    public async Task NewRows_ShouldAnimateOnDetectionButNotOnBaselineOrLaterPolls()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run()] };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), clock);
        await engine.InitializeAsync(cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), cancellation);
        var monitor = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        await monitor.InitializeAsync(cancellation);
        Assert.False(Assert.Single(monitor.VisiblePipelines).AnimateArrival);

        provider.Runs.Add(FakePipelineProvider.Run(101, PipelineStatus.Queued) with { StartedAt = null });
        clock.Advance();
        await monitor.RefreshAsync(cancellation);
        Assert.Equal(101, Assert.Single(monitor.VisiblePipelines, row => row.AnimateArrival).RunId);

        clock.Advance();
        await monitor.RefreshAsync(cancellation);
        Assert.DoesNotContain(monitor.VisiblePipelines, row => row.AnimateArrival);
    }

    [Theory]
    [InlineData(0, 6, PipelineStatus.Running, 0)]
    [InlineData(1, 6, PipelineStatus.Running, 1.0 / 6)]
    [InlineData(6, 6, PipelineStatus.Failed, 1)]
    [InlineData(0, 0, PipelineStatus.Running, 0)]
    [InlineData(0, 0, PipelineStatus.Succeeded, 1)]
    public void StageProgress_ShouldReflectCompletedJobs_WithoutInventingPartialProgress(int completed, int total, PipelineStatus status, double fraction)
    {
        var snapshot = new StageSnapshot("deploy", "Deploy", 1, status, null, null, null, "", [])
        {
            CompletedJobs = completed, TotalJobs = total,
        };
        StageViewModel stage = StageViewModel.FromSnapshot(snapshot, new TestClock().Now);
        Assert.Equal(fraction, stage.ProgressFraction);
        Assert.Equal(total > 0 ? $"{completed}/{total} jobs completed" : "Job progress unavailable", stage.ProgressLabel);
    }

    [Theory]
    [InlineData(PipelineStatus.Succeeded, "Run succeeded")]
    [InlineData(PipelineStatus.Failed, "Run failed")]
    public async Task LiveNotifications_ShouldDeliverSuccessAndFailureOnce_WithoutWindowFocus(PipelineStatus status, string title)
    {
        var clock = new TestClock();
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run()] };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), clock);
        var notifications = new RecordingWindowsNotifications();
        var model = new MonitorViewModel(notifications, engine, provider);
        var cancellation = TestContext.Current.CancellationToken;
        await model.InitializeAsync(cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), cancellation);
        await model.RefreshAsync(cancellation);
        Assert.Empty(notifications.Sent);
        model.UpdateWindowInteraction(false, false);

        clock.Advance();
        provider.Runs[0] = provider.Runs[0] with { Status = status, FinishedAt = clock.Now };
        await model.RefreshAsync(cancellation);

        Assert.Equal(title, Assert.Single(notifications.Sent).Title);
        Assert.Contains(FakePipelineProvider.Pipeline.Name, notifications.Sent[0].Message);
        Assert.False(model.HasNotification);
        clock.Advance();
        await model.RefreshAsync(cancellation);
        Assert.Single(notifications.Sent);
    }

    [Theory]
    [InlineData(false, false, 0.35)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 0.35)]
    [InlineData(true, true, 1)]
    public void Opacity_ShouldIgnoreOrdinaryHoverWithoutStatusBarEntry(bool focused, bool hovered, double expected)
    {
        var model = new MonitorViewModel(new RecordingWindowsNotifications()) { OpacityPercent = 35 };

        model.UpdateWindowInteraction(focused, hovered);

        Assert.Equal(expected, model.TargetOpacity);
        Assert.Equal(35, model.OpacityPercent);
    }

    [Fact]
    public void Opacity_ShouldReturnToLatestSetting_OnlyAfterFocusAndHoverEnd()
    {
        var model = new MonitorViewModel(new RecordingWindowsNotifications()) { OpacityPercent = 30 };
        model.UpdateWindowInteraction(true, true);
        model.OpacityPercent = 45;
        Assert.Equal(1, model.TargetOpacity);

        model.UpdateWindowInteraction(true, false);
        Assert.Equal(1, model.TargetOpacity);

        model.UpdateWindowInteraction(false, true, true);
        Assert.Equal(1, model.TargetOpacity);
        model.UpdateWindowInteraction(false, true, false);
        Assert.Equal(1, model.TargetOpacity);

        model.UpdateWindowInteraction(false, false);
        Assert.Equal(0.45, model.TargetOpacity);
        Assert.Equal(45, model.OpacityPercent);
        model.UpdateWindowInteraction(false, true);
        Assert.Equal(0.45, model.TargetOpacity);
    }

    [Fact]
    public async Task Topmost_ShouldPersistIndependentlyOfUnsavedPreferences_AndReportWriteFailure()
    {
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(new FakePipelineProvider(), store, new TestClock());
        var model = new MonitorViewModel(new RecordingWindowsNotifications(), engine);
        await model.InitializeAsync(TestContext.Current.CancellationToken);
        model.AlwaysOnTop = true;
        model.OpacityPercent = 35;
        await model.SaveAlwaysOnTopAsync(TestContext.Current.CancellationToken);
        Assert.True(store.State.Preferences.AlwaysOnTop);
        Assert.Equal(100, store.State.Preferences.OpacityPercent);

        using var restarted = new MonitorEngine(new FakePipelineProvider(), store, new TestClock());
        var restored = new MonitorViewModel(new RecordingWindowsNotifications(), restarted);
        await restored.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.True(restored.AlwaysOnTop);
        store.SaveFailure = new System.IO.IOException("Disk unavailable");
        restored.AlwaysOnTop = false;
        await Assert.ThrowsAsync<System.IO.IOException>(() => restored.SaveAlwaysOnTopAsync(TestContext.Current.CancellationToken));
        Assert.True(store.State.Preferences.AlwaysOnTop);
    }

    [Fact]
    public void Passthrough_ShouldRequireStatusBarOrFocus_EvenAtFullConfiguredOpacity()
    {
        var model = new MonitorViewModel(new RecordingWindowsNotifications()) { OpacityPercent = 100 };
        model.UpdateWindowInteraction(false, true);
        Assert.False(model.IsInteractive);
        model.UpdateWindowInteraction(false, true, true);
        Assert.True(model.IsInteractive);
        model.UpdateWindowInteraction(false, true);
        Assert.True(model.IsInteractive);
        model.UpdateWindowInteraction(false, false);
        Assert.False(model.IsInteractive);
        model.UpdateWindowInteraction(true, false);
        Assert.True(model.IsInteractive);
    }

    [Fact]
    public void PassiveOverlay_ShouldRequireTopmost_AndRestoreChromeOnStatusBarEntryOrFocus()
    {
        var model = new MonitorViewModel(new RecordingWindowsNotifications());
        Assert.False(model.IsPassiveOverlay);
        model.AlwaysOnTop = true;
        Assert.True(model.IsPassiveOverlay);
        model.UpdateWindowInteraction(false, true);
        Assert.True(model.IsPassiveOverlay);
        model.UpdateWindowInteraction(false, true, true);
        Assert.False(model.IsPassiveOverlay);
        model.UpdateWindowInteraction(false, true);
        Assert.False(model.IsPassiveOverlay);
        model.UpdateWindowInteraction(false, false);
        Assert.True(model.IsPassiveOverlay);
        model.UpdateWindowInteraction(true, false);
        Assert.False(model.IsPassiveOverlay);
        model.UpdateWindowInteraction(false, false);
        model.AlwaysOnTop = false;
        Assert.False(model.IsPassiveOverlay);
    }

    [Fact]
    public void HiddenHoverButton_ShouldNotReveal_ButFocusStillEnablesInteraction()
    {
        var model = new MonitorViewModel(new RecordingWindowsNotifications())
        {
            AlwaysOnTop = true, ShowHoverButton = false, OpacityPercent = 35,
        };
        model.UpdateWindowInteraction(false, true, true);
        Assert.True(model.IsPassiveOverlay);
        model.UpdateWindowInteraction(true, false);
        Assert.True(model.IsInteractive);
        Assert.Equal(1, model.TargetOpacity);
    }

    [Fact]
    public async Task HoverButton_ShouldRestoreSettings_AndSavePositionWithoutOtherUnsavedChanges()
    {
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(new FakePipelineProvider(), store, new TestClock());
        var model = new MonitorViewModel(new RecordingWindowsNotifications(), engine);
        await model.InitializeAsync(TestContext.Current.CancellationToken);
        model.OpacityPercent = 35;
        await model.SaveHoverButtonPositionAsync(-150, 250, TestContext.Current.CancellationToken);
        Assert.Equal(100, store.State.Preferences.OpacityPercent);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            model.SaveHoverButtonPositionAsync(double.NaN, 10, TestContext.Current.CancellationToken));
        Assert.Equal(-150, store.State.Preferences.HoverButtonLeft);
        model.ShowHoverButton = false;
        await model.SavePreferencesAsync(TestContext.Current.CancellationToken);
        using var restarted = new MonitorEngine(new FakePipelineProvider(), store, new TestClock());
        var restored = new MonitorViewModel(new RecordingWindowsNotifications(), restarted);
        await restored.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.False(restored.ShowHoverButton);
        Assert.Equal(-150, restored.HoverButtonLeft);
        Assert.Equal(250, restored.HoverButtonTop);
        store.SaveFailure = new System.IO.IOException("Disk unavailable");
        await Assert.ThrowsAsync<System.IO.IOException>(() =>
            restored.SaveHoverButtonPositionAsync(50, 60, TestContext.Current.CancellationToken));
        Assert.Equal(-150, restored.HoverButtonLeft);
        Assert.Equal(-150, store.State.Preferences.HoverButtonLeft);
    }

    [Fact]
    public void CompactViewport_ShouldPreserveDetailsSelectionAndFiltersWhileChangingPresentation()
    {
        var model = new MonitorViewModel(new RecordingWindowsNotifications());
        var stage = model.VisiblePipelines[0].Stages[0];
        model.SelectStageCommand.Execute(stage);
        model.UpdateViewport(360, 240);
        Assert.True(model.IsCompact);
        Assert.False(model.ShowDetails);
        Assert.Same(stage, model.SelectedStage);
        Assert.True(model.DetailsOpen);
        model.UpdateViewport(599, 540);
        Assert.True(model.IsCompact);
        model.UpdateViewport(600, 240);
        Assert.False(model.IsCompact);
        Assert.True(model.ShowDetails);
    }

    [Fact]
    public void Filtering_ShouldCombineSearchAndStatus_AndClearHiddenDetails()
    {
        var model = new MonitorViewModel(new RecordingWindowsNotifications()) { SearchText = "northstar", Filter = "Needs attention" };

        Assert.Equal(2, model.VisiblePipelines.Count);
        Assert.All(model.VisiblePipelines, pipeline => Assert.True(pipeline.State is RunState.Failed or RunState.WaitingForApproval));

        model.SearchText = "not a sample pipeline";

        Assert.Empty(model.VisiblePipelines);
        Assert.Null(model.SelectedPipeline);
        Assert.Null(model.SelectedStage);
        Assert.False(model.HasResults);
    }

    [Fact]
    public void StageSelection_ShouldSwitchPipelineAndShowTheClickedStage()
    {
        var model = new MonitorViewModel(new RecordingWindowsNotifications());
        PipelineViewModel pipeline = Assert.Single(model.VisiblePipelines, pipeline => pipeline.State == RunState.Failed);
        StageViewModel stage = pipeline.Stages[2];
        Assert.False(model.DetailsOpen);

        model.SelectStageCommand.Execute(stage);

        Assert.Same(pipeline, model.SelectedPipeline);
        Assert.Same(stage, model.SelectedStage);
        Assert.Equal(RunState.Skipped, model.SelectedStage?.State);
        Assert.True(model.DetailsOpen);

        model.CloseDetailsCommand.Execute(null);

        Assert.False(model.DetailsOpen);
        Assert.Same(stage, model.SelectedStage);

        model.SelectStageCommand.Execute(stage);
        model.SearchText = "no matching pipeline";

        Assert.False(model.DetailsOpen);
        Assert.Null(model.SelectedStage);
    }

    [Fact]
    public void Tick_ShouldUpdateRunningAndApprovalTimers_WithoutChangingFinishedRuns()
    {
        var model = new MonitorViewModel(new RecordingWindowsNotifications());
        PipelineViewModel approval = Assert.Single(model.VisiblePipelines, pipeline => pipeline.NeedsApproval);
        PipelineViewModel finished = Assert.Single(model.VisiblePipelines, pipeline => pipeline.State == RunState.Succeeded);
        string finishedTime = finished.ElapsedLabel;

        model.Tick(TimeSpan.FromSeconds(65));

        Assert.Equal("13:05", approval.ElapsedLabel);
        Assert.Equal("04:05", approval.ApprovalWaitLabel);
        Assert.Equal(finishedTime, finished.ElapsedLabel);
    }

    [Fact]
    public void CompleteRun_ShouldUpdateStagesAndSummary_AndResetShouldRestoreDemo()
    {
        var model = new MonitorViewModel(new RecordingWindowsNotifications()) { NotificationChannel = "In-app popup" };
        PipelineViewModel running = Assert.Single(model.VisiblePipelines, pipeline => pipeline.State == RunState.Running);
        model.SelectStageCommand.Execute(running.Stages[1]);

        model.CompleteRunCommand.Execute(null);

        Assert.Equal(0, model.RunningCount);
        Assert.Equal(2, model.HealthyCount);
        Assert.All(running.Stages, stage => Assert.Equal(RunState.Succeeded, stage.State));
        Assert.Contains("simulated run", running.Stages[1].Description);
        Assert.Contains(running.Name, model.Notification);
        Assert.True(model.HasNotification);

        model.ResetDemoCommand.Execute(null);

        Assert.Equal(1, model.RunningCount);
        Assert.False(model.HasNotification);
        Assert.True(model.SelectedStage?.NeedsApproval);
    }

    [Fact]
    public void CompleteRun_ShouldRemoveFinishedRunFromRunningFilter()
    {
        var model = new MonitorViewModel(new RecordingWindowsNotifications()) { Filter = "Running", NotificationChannel = "In-app popup" };

        model.CompleteRunCommand.Execute(null);

        Assert.Empty(model.VisiblePipelines);
        Assert.Null(model.SelectedStage);
        Assert.Contains("Run completed", model.Notification);
    }

    [Theory]
    [InlineData(false, "Following pipeline")]
    [InlineData(true, "Following this run only")]
    public void Adding_ShouldUseRequestedScope_AndRejectDuplicates(bool onlyRun, string tracking)
    {
        var monitor = new MonitorViewModel(new RecordingWindowsNotifications());
        var add = new AddPipelineViewModel(monitor) { Query = "Inventory", OnlyThisRun = onlyRun };

        add.AddCommand.Execute(null);

        Assert.Equal(7, monitor.VisiblePipelines.Count);
        Assert.Equal(tracking, monitor.SelectedPipeline?.TrackingLabel);
        Assert.Contains("added", add.Message);

        add.AddCommand.Execute(null);

        Assert.Equal(7, monitor.VisiblePipelines.Count);
        Assert.Contains("already monitored", add.Message);
    }

    [Fact]
    public void Catalog_ShouldAcceptOnlyKnownSampleLinks_AndReportInvalidSelection()
    {
        var monitor = new MonitorViewModel(new RecordingWindowsNotifications());
        var add = new AddPipelineViewModel(monitor, MockPipelines.Create().Last().SampleLink);
        Assert.Single(add.Matches);

        add.Query = "https://unrelated.example/pipeline";
        Assert.Empty(add.Matches);
        Assert.Null(add.SelectedSample);
        Assert.Contains("no API request", add.Message);

        add.AddCommand.Execute(null);
        Assert.Equal(6, monitor.VisiblePipelines.Count);
        Assert.Contains("Select a sample", add.Message);
    }

    [Fact]
    public void WindowsNotifications_ShouldDeliverWithoutAnInAppOverlay()
    {
        var notifications = new RecordingWindowsNotifications();
        var model = new MonitorViewModel(notifications);
        model.PreviewNotificationCommand.Execute(null);
        Assert.Equal("Test notification", Assert.Single(notifications.Sent).Title);
        Assert.False(model.HasNotification);
        Assert.Contains("Sent to Windows", model.NotificationStatus);

        model.NotificationChannel = "In-app popup";
        model.PreviewNotificationCommand.Execute(null);
        Assert.Single(notifications.Sent);
        Assert.True(model.HasNotification);
        model.DismissNotificationCommand.Execute(null);
        Assert.False(model.HasNotification);
    }

    [Fact]
    public void WindowsNotificationFailures_ShouldBeReportedInsteadOfClaimingSuccess()
    {
        var notifications = new RecordingWindowsNotifications { SendError = new InvalidOperationException("Notifications are disabled.") };
        var model = new MonitorViewModel(notifications);

        model.PreviewNotificationCommand.Execute(null);

        Assert.Empty(notifications.Sent);
        Assert.Contains("disabled", model.NotificationStatus);
        Assert.Contains("Notification error", model.Notification);

        notifications.Fail("Windows rejected the notification.");

        Assert.Contains("rejected", model.NotificationStatus);
        Assert.Contains("rejected", model.Notification);
    }
}
