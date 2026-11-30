namespace PipelineMonitor.Desktop.ViewModels;

public enum RunState
{
    Queued,
    Running,
    Succeeded,
    Failed,
    WaitingForApproval,
    Skipped,
    Cancelled,
    SucceededWithIssues,
    Unknown,
}
