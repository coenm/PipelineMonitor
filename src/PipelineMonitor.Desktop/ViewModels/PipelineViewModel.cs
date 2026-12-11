namespace PipelineMonitor.Desktop.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using PipelineMonitor.AzureDevOps;
using PipelineMonitor.Core;

public sealed class PipelineViewModel(
    int id,
    string name,
    string project,
    string branch,
    string runNumber,
    RunState state,
    TimeSpan elapsed,
    IReadOnlyList<StageViewModel> stages) : ObservableObject
{
    private TimeSpan _elapsed = elapsed;
    private TimeSpan _approvalWait = TimeSpan.FromMinutes(3);
    private bool _approvalTimeKnown = true;

    public string Key { get; init; } = id.ToString();
    public string PipelineKey { get; init; } = id.ToString();
    public string WatchKey { get; init; } = string.Empty;
    public string? PinnedWatchKey { get; set; }
    public bool IsPinned => PinnedWatchKey is not null;
    public PipelineGroupViewModel Group { get; set; } = new(id.ToString(), name, project) { PipelineWatchKey = id.ToString(), ScopeLabel = "Following pipeline" };
    public DateTimeOffset QueuedAt { get; init; }
    public int RunId { get; init; }
    public bool HasRun => RunId > 0;
    public bool CanDismiss => HasRun && State is RunState.Succeeded or RunState.SucceededWithIssues or RunState.Cancelled or RunState.Failed;
    public bool AnimateArrival { get; set; }
    internal long? ArrivalAnimationStartedAt { get; set; }
    public IReadOnlyList<RunSnapshot> NewerRuns { get; set; } = [];
    public bool HasNewerRuns => NewerRuns.Count > 0;
    public string NewerRunsLabel => $"{NewerRuns.Count} new";
    public string RemoveLabel => IsPinned ? "Unpin run" : "Stop following pipeline";
    public Uri? BrowserLink { get; init; }
    public string SyncStatus { get; init; } = "Demo data";
    public bool IsStale { get; init; }
    public bool IsPaused { get; init; }
    public int Id { get; } = id;
    public string Name { get; } = name;
    public string DisplayName => BrowserLink is null ? Name : $"{Name} {RunNumber}";
    public string Project { get; } = project;
    public string Branch { get; } = branch;
    public string RunNumber { get; } = runNumber;
    public IReadOnlyList<StageViewModel> Stages { get; } = stages;
    public RunState State { get; private set; } = state;
    public string StateLabel => StageViewModel.LabelFor(State) + (IsPaused ? " (paused)" : IsStale ? " (stale)" : "");
    public string ElapsedLabel => $"{(int)_elapsed.TotalMinutes:00}:{_elapsed.Seconds:00}";
    public string ApprovalWaitLabel => _approvalTimeKnown ? StageViewModel.FormatDuration(_approvalWait) : "timestamp unavailable";
    public string TrackingLabel { get; set; } = "Following pipeline";
    public bool NeedsApproval => State == RunState.WaitingForApproval;
    public string SampleLink => $"https://dev.azure.com/sample/demo/_build?definitionId={Id}";

    public static PipelineViewModel FromSnapshot(RunSnapshot run, Watch watch, WatchHealth? health, DateTimeOffset now)
    {
        if (!watch.Enabled)
        {
            now = health?.LastSuccess ?? watch.Checkpoint ?? now;
        }
        DateTimeOffset? approval = run.Stages.Where(stage => stage.Status == PipelineStatus.WaitingForApproval)
            .Select(stage => stage.ApprovalSince).Min();
        return new(run.Pipeline.DefinitionId, run.Pipeline.Name, $"{run.Pipeline.Organization} / {run.Pipeline.Project}",
            run.Branch, $"#{run.Number}", StageViewModel.MapState(run.Status),
            (run.IsActive ? now : run.FinishedAt ?? now) - (run.StartedAt ?? run.QueuedAt),
            run.Stages.Select(stage => StageViewModel.FromSnapshot(stage, now,
                stage.TimelineRecordId is string recordId
                    ? AzureDevOpsLink.StageBrowserUri(run.Pipeline.Organization, run.Pipeline.Project, run.Id, recordId) : null)).ToArray())
        {
            Key = run.Key,
            PipelineKey = run.Pipeline.Key,
            WatchKey = watch.Key,
            QueuedAt = run.QueuedAt,
            RunId = run.Id,
            PinnedWatchKey = watch.RunId is not null ? watch.Key : null,
            BrowserLink = AzureDevOpsLink.BrowserUri(run.Pipeline.Organization, run.Pipeline.Project, run.Pipeline.DefinitionId, run.Id),
            TrackingLabel = watch.RunId is null ? $"Following pipeline{(watch.Branch.Length == 0 ? "" : $" / {watch.Branch}")}" : "Following this run only",
            IsStale = health?.Error is not null,
            IsPaused = !watch.Enabled,
            SyncStatus = $"Last update: {health?.LastSuccess?.ToLocalTime().ToString("G") ?? "not yet synchronized"}\n{(!watch.Enabled ? "Monitoring paused. Resume in Manage pipelines." : health?.Error)}",
            _approvalTimeKnown = approval is not null,
            _approvalWait = approval is DateTimeOffset since ? now - since : TimeSpan.Zero,
        };
    }

    public void Tick(TimeSpan delta)
    {
        if (IsPaused)
        {
            return;
        }
        foreach (StageViewModel stage in Stages)
        {
            stage.Tick(delta);
        }
        if (State is RunState.Running or RunState.WaitingForApproval or RunState.Queued)
        {
            _elapsed += delta;
            OnPropertyChanged(nameof(ElapsedLabel));
        }

        if (NeedsApproval)
        {
            _approvalWait += delta;
            OnPropertyChanged(nameof(ApprovalWaitLabel));
        }
    }

    public void CompleteDemoRun()
    {
        foreach (StageViewModel stage in Stages.Where(stage => stage.State is RunState.Running or RunState.Queued))
        {
            stage.CompleteDemo();
        }

        State = RunState.Succeeded;
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StateLabel));
        OnPropertyChanged(nameof(NeedsApproval));
    }
}
