namespace PipelineMonitor.Desktop.Tests;

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PipelineMonitor.Core;
using PipelineMonitor.Desktop.ViewModels;
using Xunit;

public sealed class MonitorEngineTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Retention_ShouldKeepLatestKnownRunPerBranchAcrossRestart()
    {
        var clock = new TestClock();
        var provider = new FakePipelineProvider
        {
            Runs = Enumerable.Range(100, 25).Select(id => FakePipelineProvider.Run(id, PipelineStatus.Succeeded, $"refs/heads/branch-{id}")
                with { QueuedAt = clock.Now.AddMinutes(id - 125), FinishedAt = clock.Now }).ToList(),
        };
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(provider, store, clock);
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        await engine.PollAsync(Cancellation);
        Assert.Equal(25, engine.State.Watches[0].Runs.Count);
        provider.Runs.Clear();
        using var restarted = new MonitorEngine(provider, store, clock);
        var monitor = new MonitorViewModel(new RecordingWindowsNotifications(), restarted, provider);
        await monitor.InitializeAsync(Cancellation);
        Assert.Equal(25, monitor.VisiblePipelines.Count);
    }

    [Fact]
    public async Task LinkSelection_ShouldDefaultToRunOrPipelineAccordingToTheResolvedLink()
    {
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run()], ResolvedRunId = 100 };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), new TestClock());
        var monitor = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        var add = new AddDevOpsPipelineViewModel(monitor, "https://dev.azure.com/sample/demo/_build?buildId=100");
        await add.SearchAsync(false, Cancellation);
        Assert.True(add.OnlyThisRun);
        Assert.Equal(100, add.SelectedRun?.Id);
        provider.ResolvedRunId = null;
        add.Query = "https://dev.azure.com/sample/demo/_build?definitionId=12";
        await add.SearchAsync(false, Cancellation);
        Assert.False(add.OnlyThisRun);
        Assert.Null(add.SelectedRun);
    }

    [Fact]
    public async Task Poll_ShouldKeepParallelRuns_DeduplicateSelections_AndRememberCompletionAcrossRestart()
    {
        var clock = new TestClock();
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run(), FakePipelineProvider.Run(101)] };
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(provider, store, clock);
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline, 100), Cancellation);
        MonitorUpdate baseline = await engine.PollAsync(Cancellation);
        Assert.Empty(baseline.Events);
        Assert.Equal(2, baseline.State.Watches[0].Runs.Count);
        Assert.Equal(2, provider.DetailCalls);

        clock.Advance();
        provider.Runs[0] = provider.Runs[0] with { Status = PipelineStatus.Succeeded, FinishedAt = clock.Now };
        MonitorUpdate completed = await engine.PollAsync(Cancellation);
        Assert.Single(completed.Events);
        Assert.Equal(PipelineStatus.Running, completed.State.Watches[0].Runs.Single(run => run.Id == 101).Status);
        Assert.Equal(4, provider.DetailCalls);

        using var restarted = new MonitorEngine(provider, store, clock);
        await restarted.InitializeAsync(Cancellation);
        Assert.Empty((await restarted.PollAsync(Cancellation)).Events);
    }

    [Fact]
    public async Task Poll_ShouldCatchRunsFinishedBetweenPolls_AndFilterBranches()
    {
        var clock = new TestClock();
        var provider = new FakePipelineProvider();
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), clock);
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline, Branch: "main"), Cancellation);
        await engine.PollAsync(Cancellation);
        clock.Advance();
        provider.Runs = [
            FakePipelineProvider.Run() with { Status = PipelineStatus.Failed, FinishedAt = clock.Now },
            FakePipelineProvider.Run(101, branch: "refs/heads/other") with { Status = PipelineStatus.Succeeded, FinishedAt = clock.Now },
        ];
        MonitorUpdate update = await engine.PollAsync(Cancellation);
        Assert.Single(update.Events);
        Assert.Single(update.State.Watches[0].Runs);
        Assert.Equal(PipelineStatus.Failed, update.State.Watches[0].Runs[0].Status);
    }

    [Fact]
    public async Task Poll_ShouldNotifyApprovalOncePerStageAttempt()
    {
        var clock = new TestClock();
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run()] };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), clock);
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        await engine.PollAsync(Cancellation);
        var stage = new StageSnapshot("deploy", "Deploy", 1, PipelineStatus.WaitingForApproval, null, null, clock.Now, "", []);
        clock.Advance();
        provider.Runs[0] = provider.Runs[0] with { Stages = [stage] };
        Assert.Single((await engine.PollAsync(Cancellation)).Events);
        clock.Advance();
        Assert.Empty((await engine.PollAsync(Cancellation)).Events);
        clock.Advance();
        provider.Runs[0] = provider.Runs[0] with { Stages = [stage with { Attempt = 2 }] };
        Assert.Single((await engine.PollAsync(Cancellation)).Events);
    }

    [Fact]
    public async Task Poll_ShouldPreserveLastGoodData_AndRespectOrganizationRetryAfterEvenOnRefresh()
    {
        var clock = new TestClock();
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run()] };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), clock);
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline with { DefinitionId = 13 }), Cancellation);
        await engine.PollAsync(Cancellation);
        clock.Advance();
        provider.Error = new ProviderException("Rate limited", TimeSpan.FromMinutes(5));
        MonitorUpdate failure = await engine.PollAsync(Cancellation);
        Assert.Empty(failure.Events);
        Assert.Equal(PipelineStatus.Running, failure.State.Watches[0].Runs[0].Status);
        Assert.All(failure.Health, health => Assert.NotNull(health.Error));
        int calls = provider.ListCalls;
        engine.RequestRefresh();
        clock.Advance(60);
        await engine.PollAsync(Cancellation);
        Assert.Equal(calls, provider.ListCalls);
        provider.Error = null;
        clock.Advance(241);
        Assert.All((await engine.PollAsync(Cancellation)).Health, health => Assert.Null(health.Error));
    }

    [Fact]
    public async Task Poll_ShouldSerializeOverlappingRequests_AndCancelCleanly()
    {
        var provider = new FakePipelineProvider { ListGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), new TestClock());
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        Task<MonitorUpdate> first = engine.PollAsync(cancellation.Token);
        Task<MonitorUpdate> second = engine.PollAsync(Cancellation);
        Assert.Equal(1, provider.ListCalls);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        provider.ListGate.SetResult();
        await second;
        Assert.Equal(2, provider.ListCalls);
    }

    [Fact]
    public async Task StorageFailure_ShouldNotAdvanceCheckpointOrLosePendingNotification()
    {
        var clock = new TestClock();
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run()] };
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(provider, store, clock);
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        await engine.PollAsync(Cancellation);
        DateTimeOffset? checkpoint = engine.State.Watches[0].Checkpoint;
        clock.Advance();
        provider.Runs[0] = provider.Runs[0] with { Status = PipelineStatus.Succeeded, FinishedAt = clock.Now };
        store.SaveFailure = new IOException("Storage unavailable");
        await Assert.ThrowsAsync<IOException>(() => engine.PollAsync(Cancellation));
        Assert.Equal(checkpoint, engine.State.Watches[0].Checkpoint);
        store.SaveFailure = null;
        Assert.Single((await engine.PollAsync(Cancellation)).Events);
    }

    [Fact]
    public async Task Selection_ShouldRequireSpecificRun_RejectDuplicates_AndSupportRemoval()
    {
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run()] };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), new TestClock());
        var model = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        await model.InitializeAsync(Cancellation);
        Assert.Empty(model.VisiblePipelines);
        var add = new AddDevOpsPipelineViewModel(model, "commerce");
        await add.SearchAsync(false, Cancellation);
        add.OnlyThisRun = true;
        await Assert.ThrowsAsync<ArgumentException>(() => add.AddAsync(Cancellation));
        await add.LoadRunsAsync(Cancellation);
        Assert.Null(add.SelectedRun);
        add.SelectedRun = add.Runs[0];
        await add.AddAsync(Cancellation);
        Assert.Equal(100, Assert.Single(engine.State.Watches).RunId);
        Assert.Single(model.VisiblePipelines);
        await Assert.ThrowsAsync<ArgumentException>(() => add.AddAsync(Cancellation));
        await engine.RemoveAsync(engine.State.Watches[0].Key, Cancellation);
        await model.RefreshAsync(Cancellation);
        Assert.Empty(model.VisiblePipelines);
    }

    [Fact]
    public async Task InAppNotifications_ShouldQueueConcurrentCompletionsInsteadOfOverwriting()
    {
        var clock = new TestClock();
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run(), FakePipelineProvider.Run(101)] };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), clock);
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        var model = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        await model.InitializeAsync(Cancellation);
        model.NotificationChannel = "In-app popup";
        clock.Advance();
        provider.Runs = provider.Runs.Select(run => run with { Status = PipelineStatus.Succeeded, FinishedAt = clock.Now }).ToList();
        await model.RefreshAsync(Cancellation);
        Assert.Contains("#100", model.Notification);
        model.DismissNotificationCommand.Execute(null);
        Assert.Contains("#101", model.Notification);
        model.DismissNotificationCommand.Execute(null);
        Assert.False(model.HasNotification);
        Assert.Throws<InvalidOperationException>(() => model.ResetDemoCommand.Execute(null));
    }

    [Fact]
    public async Task Preferences_ShouldValidateAndPersist()
    {
        var store = new MemoryStateStore();
        using var engine = new MonitorEngine(new FakePipelineProvider(), store, new TestClock());
        await engine.InitializeAsync(Cancellation);
        await Assert.ThrowsAsync<ArgumentException>(() => engine.SavePreferencesAsync(new() { ActivePollSeconds = 0 }, Cancellation));
        await Assert.ThrowsAsync<ArgumentException>(() => engine.SavePreferencesAsync(new() { OpacityPercent = double.NaN }, Cancellation));
        await engine.SavePreferencesAsync(new() { ActivePollSeconds = 7, IdlePollSeconds = 91, ShowInTaskbar = false }, Cancellation);
        using var restarted = new MonitorEngine(new FakePipelineProvider(), store, new TestClock());
        var model = new MonitorViewModel(new RecordingWindowsNotifications(), restarted);
        await model.InitializeAsync(Cancellation);
        Assert.Equal(7, model.ActivePollSeconds);
        Assert.Equal(91, model.IdlePollSeconds);
        Assert.False(model.ShowInTaskbar);
    }

    [Fact]
    public async Task RenamedProject_ShouldNotCreateDuplicateWatch_AndEditedSearchMustClearOldSelection()
    {
        var provider = new FakePipelineProvider();
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), new TestClock());
        await engine.InitializeAsync(Cancellation);
        PipelineReference pipeline = FakePipelineProvider.Pipeline with { ProjectId = "a-stable-project-id" };
        await engine.AddAsync(new(pipeline), Cancellation);
        await Assert.ThrowsAsync<ArgumentException>(() => engine.AddAsync(new(pipeline with { Project = "Renamed project" }), Cancellation));
        var model = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        var add = new AddDevOpsPipelineViewModel(model, "commerce");
        await add.SearchAsync(false, Cancellation);
        Assert.NotNull(add.SelectedPipeline);
        add.Query = "different";
        Assert.Null(add.SelectedPipeline);
        Assert.Empty(add.Matches);
        await Assert.ThrowsAsync<ArgumentException>(() => add.AddAsync(Cancellation));
    }

    [Fact]
    public async Task RetriedRun_ShouldRemainActiveEvenIfTheServerRetainsAnEarlierFinishTime()
    {
        var clock = new TestClock();
        RunSnapshot run = FakePipelineProvider.Run() with { FinishedAt = clock.Now.AddMinutes(-10) };
        var provider = new FakePipelineProvider { Runs = [run] };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), clock);
        await engine.InitializeAsync(Cancellation);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), Cancellation);
        await engine.PollAsync(Cancellation);
        clock.Advance(16);
        await engine.PollAsync(Cancellation);
        Assert.Equal(2, provider.DetailCalls);
        Assert.True(engine.State.Watches[0].Runs[0].IsActive);
        Assert.Equal("59:16", PipelineViewModel.FromSnapshot(run, engine.State.Watches[0], null, clock.Now).ElapsedLabel);
    }
}
