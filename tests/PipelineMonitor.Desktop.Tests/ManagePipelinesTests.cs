namespace PipelineMonitor.Desktop.Tests;

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PipelineMonitor.Core;
using PipelineMonitor.Desktop.ViewModels;
using Xunit;

public sealed class ManagePipelinesTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Overview_ShouldHideSupersededSuccesses_KeepFailuresAndPins_WithoutDuplicates()
    {
        var clock = new TestClock();
        RunSnapshot Completed(int id, string branch, int queuedMinutes) => FakePipelineProvider.Run(id, PipelineStatus.Succeeded, branch) with
        {
            QueuedAt = clock.Now.AddMinutes(queuedMinutes), FinishedAt = clock.Now,
        };
        var provider = new FakePipelineProvider
        {
            Runs =
            [
                Completed(100, "refs/heads/main", -20) with { Status = PipelineStatus.Failed },
                Completed(101, "refs/heads/main", -10),
                Completed(102, "refs/heads/main", -30),
                Completed(103, "refs/heads/feature", -15),
                FakePipelineProvider.Run(104, PipelineStatus.WaitingForApproval) with { QueuedAt = clock.Now.AddMinutes(-25) },
                FakePipelineProvider.Run(105, PipelineStatus.Queued) with { QueuedAt = clock.Now.AddMinutes(-24) },
                FakePipelineProvider.Run(106) with { QueuedAt = clock.Now.AddMinutes(-23) },
            ],
        };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), clock);
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline, 102), Cancellation);
        var notifications = new RecordingWindowsNotifications();
        var monitor = new MonitorViewModel(notifications, engine, provider);
        await monitor.InitializeAsync(Cancellation);

        Assert.Equal(new[] { 101, 103, 100, 106, 105, 104, 102 }, monitor.VisiblePipelines.Select(row => row.RunId));
        Assert.True(monitor.VisiblePipelines.Single(row => row.RunId == 102).IsPinned);
        Assert.Single(monitor.GroupedPipelines.Groups!);
        monitor.Filter = "Needs attention";
        Assert.Contains(monitor.VisiblePipelines, row => row.RunId == 100);
        monitor.Filter = "All pipelines";
        monitor.VisiblePipelines[0].Group.IsExpanded = false;
        monitor.SelectedPipeline = monitor.VisiblePipelines.Single(row => row.RunId == 106);

        clock.Advance();
        provider.Runs[6] = provider.Runs[6] with { Status = PipelineStatus.Failed, FinishedAt = clock.Now };
        await monitor.RefreshAsync(Cancellation);

        Assert.Equal(RunState.Failed, monitor.VisiblePipelines.Single(row => row.RunId == 106).State);
        Assert.Contains(notifications.Sent, notification => notification.Title == "Run failed");
        Assert.False(monitor.VisiblePipelines[0].Group.IsExpanded);
        Assert.Contains(monitor.SelectedPipeline, monitor.VisiblePipelines);
        Assert.Contains(engine.State.Watches[0].Runs, run => run.Id == 106);

        await monitor.RemoveSelectionAsync(engine.State.Watches.Single(watch => watch.RunId == 102).Key, Cancellation);
        Assert.DoesNotContain(monitor.VisiblePipelines, row => row.RunId == 102);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline, 101), Cancellation);
        await monitor.RefreshAsync(Cancellation);
        Assert.Single(monitor.VisiblePipelines, row => row.RunId == 101);
        Assert.True(monitor.VisiblePipelines.Single(row => row.RunId == 101).IsPinned);
        await monitor.RemoveSelectionAsync(engine.State.Watches.Single(watch => watch.RunId is null).Key, Cancellation);
        Assert.Equal(101, Assert.Single(monitor.VisiblePipelines).RunId);
        Assert.False(monitor.VisiblePipelines[0].Group.FollowsPipeline);
        Assert.True(monitor.VisiblePipelines[0].IsPinned);
    }

    [Fact]
    public async Task Overview_ShouldIsolateOrganizations_AndUseQueueTimeThenRunId_NotFinishTime()
    {
        var clock = new TestClock();
        var other = FakePipelineProvider.Pipeline with { Organization = "other" };
        var provider = new FakePipelineProvider
        {
            Runs =
            [
                FakePipelineProvider.Run(100, PipelineStatus.Succeeded) with { QueuedAt = clock.Now.AddMinutes(-2), FinishedAt = clock.Now },
                FakePipelineProvider.Run(101, PipelineStatus.Cancelled) with { QueuedAt = clock.Now.AddMinutes(-1), FinishedAt = clock.Now.AddSeconds(-10) },
                FakePipelineProvider.Run(102, PipelineStatus.Succeeded) with { QueuedAt = clock.Now.AddMinutes(-1), FinishedAt = clock.Now.AddSeconds(-20) },
                FakePipelineProvider.Run(100, PipelineStatus.Succeeded) with { Pipeline = other, FinishedAt = clock.Now },
            ],
        };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), clock);
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        await engine.AddAsync(new(other), Cancellation);
        var monitor = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        await monitor.InitializeAsync(Cancellation);

        Assert.Equal(new[] { 102, 101 }, monitor.VisiblePipelines.Where(row => row.PipelineKey == FakePipelineProvider.Pipeline.Key).Select(row => row.RunId));
        Assert.Equal(100, monitor.VisiblePipelines.Single(row => row.PipelineKey == other.Key).RunId);
        Assert.Equal(2, monitor.GroupedPipelines.Groups!.Count);
    }

    [Fact]
    public async Task RemoveFromView_ShouldRemoveAllSelectionsForThatPipeline_WithoutWaitingForAnotherPoll()
    {
        PipelineReference other = FakePipelineProvider.Pipeline with { Organization = "another" };
        var provider = new FakePipelineProvider
        {
            Runs = [FakePipelineProvider.Run(), FakePipelineProvider.Run() with { Pipeline = other }],
        };
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(provider, store, new TestClock());
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline, 100), Cancellation);
        await engine.AddAsync(new(other), Cancellation);
        var monitor = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        await monitor.InitializeAsync(Cancellation);
        Assert.Equal(2, monitor.VisiblePipelines.Count);
        int calls = provider.ListCalls;

        await monitor.RemovePipelineAsync(FakePipelineProvider.Pipeline.Key, Cancellation);

        Assert.Equal(other.Key, Assert.Single(monitor.VisiblePipelines).PipelineKey);
        Assert.Equal(other.Key, Assert.Single(store.State.Watches).Pipeline.Key);
        Assert.Equal(calls, provider.ListCalls);
        using var restarted = new MonitorEngine(provider, store, new TestClock());
        await restarted.InitializeAsync(Cancellation);
        Assert.Equal(other.Key, Assert.Single(restarted.State.Watches).Pipeline.Key);
    }

    [Fact]
    public async Task Management_ShouldIncludeFilteredOutSelections_AndRemoveOnlyTheChosenScope()
    {
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run()] };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), new TestClock());
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline, 100), Cancellation);
        var monitor = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        await monitor.InitializeAsync(Cancellation);
        monitor.SearchText = "no matches";
        var manager = new ManagePipelinesViewModel(monitor);
        await manager.ReloadAsync(Cancellation);
        Assert.Equal(2, manager.Items.Count);
        Assert.Empty(monitor.VisiblePipelines);
        manager.SelectedItem = manager.Items.Single(item => item.CanEditBranch);

        await manager.RemoveAsync(Cancellation);
        monitor.SearchText = "";

        Assert.Equal(100, Assert.Single(engine.State.Watches).RunId);
        Assert.Single(monitor.VisiblePipelines);
        Assert.False(manager.CanEditBranch);
    }

    [Fact]
    public async Task BranchEdit_ShouldClearOldRows_AndStartASilentBaselineForTheNewBranch()
    {
        var provider = new FakePipelineProvider
        {
            Runs = [FakePipelineProvider.Run(), FakePipelineProvider.Run(101, branch: "refs/heads/release")],
        };
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(provider, store, new TestClock());
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline, Branch: "main"), Cancellation);
        var notifications = new RecordingWindowsNotifications();
        var monitor = new MonitorViewModel(notifications, engine, provider);
        await monitor.InitializeAsync(Cancellation);
        var manager = new ManagePipelinesViewModel(monitor);
        await manager.ReloadAsync(Cancellation);
        manager.Branch = " release ";

        await manager.SaveAsync(Cancellation);

        Assert.Equal("release", store.State.Watches[0].Branch);
        Assert.Null(store.State.Watches[0].Checkpoint);
        Assert.Empty(store.State.Watches[0].Runs);
        Assert.Equal("No run yet", Assert.Single(monitor.VisiblePipelines).RunNumber);
        await monitor.RefreshAsync(Cancellation);
        Assert.Equal("#101", Assert.Single(monitor.VisiblePipelines).RunNumber);
        Assert.Empty(notifications.Sent);
    }

    [Fact]
    public async Task Pause_ShouldSurviveRestart_AndResumeShouldCatchUp()
    {
        var clock = new TestClock();
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run()] };
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(provider, store, clock);
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        var monitor = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        await monitor.InitializeAsync(Cancellation);
        var manager = new ManagePipelinesViewModel(monitor);
        await manager.ReloadAsync(Cancellation);
        manager.Enabled = false;
        await manager.SaveAsync(Cancellation);
        PipelineViewModel row = Assert.Single(monitor.VisiblePipelines);
        Assert.True(row.IsPaused);
        string elapsed = row.ElapsedLabel;
        row.Tick(TimeSpan.FromMinutes(1));
        Assert.Equal(elapsed, row.ElapsedLabel);
        clock.Advance();
        provider.Runs[0] = provider.Runs[0] with { Status = PipelineStatus.Succeeded, FinishedAt = clock.Now };
        int calls = provider.ListCalls;

        using var restarted = new MonitorEngine(provider, store, clock);
        await restarted.InitializeAsync(Cancellation);
        Assert.Empty((await restarted.PollAsync(Cancellation)).Events);
        Assert.Equal(calls, provider.ListCalls);
        await restarted.UpdateWatchAsync(store.State.Watches[0].Key, "", true, Cancellation);
        Assert.Single((await restarted.PollAsync(Cancellation)).Events);
    }

    [Fact]
    public async Task FailedEditsAndRemovals_ShouldLeaveSavedSelectionAndViewIntact()
    {
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run()] };
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(provider, store, new TestClock());
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        var monitor = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        await monitor.InitializeAsync(Cancellation);
        var manager = new ManagePipelinesViewModel(monitor);
        await manager.ReloadAsync(Cancellation);
        manager.Branch = "release";
        manager.Enabled = false;
        store.SaveFailure = new IOException("Disk unavailable");

        await Assert.ThrowsAsync<IOException>(() => manager.SaveAsync(Cancellation));
        await Assert.ThrowsAsync<IOException>(() => manager.RemoveAsync(Cancellation));
        await Assert.ThrowsAsync<IOException>(() => monitor.RemovePipelineAsync(FakePipelineProvider.Pipeline.Key, Cancellation));
        await Assert.ThrowsAsync<IOException>(() => monitor.RemoveSelectionAsync(engine.State.Watches[0].Key, Cancellation));

        Assert.True(store.State.Watches[0].Enabled);
        Assert.Equal("", store.State.Watches[0].Branch);
        Assert.Single(monitor.VisiblePipelines);
    }

    [Fact]
    public async Task DemoManagement_ShouldAllowRemovingSamplesWithoutBackendAccess()
    {
        var monitor = new MonitorViewModel(new RecordingWindowsNotifications()) { SearchText = "no matches" };
        var manager = new ManagePipelinesViewModel(monitor);
        await manager.ReloadAsync(Cancellation);
        Assert.Equal(6, manager.Items.Count);
        string removedKey = manager.SelectedItem!.Key;
        await manager.RemoveAsync(Cancellation);
        Assert.Equal(5, manager.Items.Count);
        monitor.SearchText = "";
        Assert.DoesNotContain(monitor.VisiblePipelines, row => row.PipelineKey == removedKey);
        Assert.False(manager.CanEditBranch);
    }
}
