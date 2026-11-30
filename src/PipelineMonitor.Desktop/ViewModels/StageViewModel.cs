namespace PipelineMonitor.Desktop.ViewModels;

using System;
using System.Collections.Generic;
using PipelineMonitor.Core;

public sealed class StageViewModel(
    string name,
    RunState state,
    string duration,
    string description,
    IReadOnlyList<string> jobs) : ObservableObject
{
    private TimeSpan? _liveElapsed;
    public string Key { get; init; } = name;
    public string Name { get; } = name;
    public RunState State { get; private set; } = state;
    public string Duration { get; private set; } = duration;
    public string Description { get; private set; } = description;
    public IReadOnlyList<string> Jobs { get; private set; } = jobs;
    public Uri? BrowserLink { get; init; }
    public int CompletedJobs { get; private set; }
    public int TotalJobs { get; init; }
    public double ProgressFraction => TotalJobs > 0 ? Math.Clamp((double)CompletedJobs / TotalJobs, 0, 1)
        : State is RunState.Succeeded or RunState.SucceededWithIssues ? 1 : 0;
    public string ProgressLabel => TotalJobs > 0 ? $"{CompletedJobs}/{TotalJobs} jobs completed" : "Job progress unavailable";
    public string HelpText => $"{StateLabel}. {ProgressLabel}. Double-click to open stage in Azure DevOps.";
    public string StateLabel => LabelFor(State);
    public bool NeedsApproval => State == RunState.WaitingForApproval;
    public bool HasFailed => State == RunState.Failed;

    public static StageViewModel FromSnapshot(StageSnapshot stage, DateTimeOffset now, Uri? browserLink = null)
    {
        bool active = stage.Status is PipelineStatus.Running or PipelineStatus.WaitingForApproval;
        TimeSpan? duration = stage.StartedAt is DateTimeOffset start ? (active ? now : stage.FinishedAt ?? now) - start : null;
        return new StageViewModel(stage.Name, MapState(stage.Status),
            duration is TimeSpan elapsed ? FormatDuration(elapsed) : "Not started",
            $"Attempt {stage.Attempt}\n{stage.Description}", stage.Jobs)
        {
            Key = stage.Id,
            BrowserLink = browserLink,
            CompletedJobs = stage.CompletedJobs,
            TotalJobs = stage.TotalJobs,
            _liveElapsed = active ? duration : null,
        };
    }

    public void Tick(TimeSpan delta)
    {
        if (_liveElapsed is TimeSpan elapsed)
        {
            _liveElapsed = elapsed + delta;
            Duration = FormatDuration(_liveElapsed.Value);
            OnPropertyChanged(nameof(Duration));
        }
    }

    public static string FormatDuration(TimeSpan elapsed) =>
        $"{(int)Math.Max(0, elapsed.TotalMinutes):00}:{Math.Max(0, elapsed.Seconds):00}";

    public static RunState MapState(PipelineStatus status) => status switch
    {
        PipelineStatus.Queued => RunState.Queued,
        PipelineStatus.Running => RunState.Running,
        PipelineStatus.WaitingForApproval => RunState.WaitingForApproval,
        PipelineStatus.Succeeded => RunState.Succeeded,
        PipelineStatus.SucceededWithIssues => RunState.SucceededWithIssues,
        PipelineStatus.Failed => RunState.Failed,
        PipelineStatus.Cancelled => RunState.Cancelled,
        PipelineStatus.Skipped => RunState.Skipped,
        _ => RunState.Unknown,
    };

    public void CompleteDemo()
    {
        State = RunState.Succeeded;
        CompletedJobs = TotalJobs;
        Duration = "Demo complete";
        Description = "This stage completed in the simulated run. No actual jobs were executed.";
        Jobs = ["All sample jobs completed"];
        OnPropertyChanged(string.Empty);
    }

    public static string LabelFor(RunState state) => state switch
    {
        RunState.WaitingForApproval => "Approval needed",
        RunState.Succeeded => "Succeeded",
        RunState.Running => "Running",
        RunState.Failed => "Failed",
        RunState.Queued => "Queued",
        RunState.Skipped => "Skipped",
        RunState.Cancelled => "Cancelled",
        RunState.SucceededWithIssues => "Succeeded with warnings",
        RunState.Unknown => "Unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };
}
