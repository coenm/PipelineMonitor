namespace PipelineMonitor.Core;

using System.Text.Json.Serialization;

public enum PipelineStatus
{
    Unknown, Queued, Running, Succeeded, SucceededWithIssues, Failed,
    WaitingForApproval, Skipped, Cancelled,
}

public sealed record PipelineReference(string Organization, string Project, int DefinitionId, string Name)
{
    public string? ProjectId { get; init; }
    [JsonIgnore]
    public string Key => $"{Organization}/{ProjectId ?? Project}/{DefinitionId}".ToUpperInvariant();
}

public sealed record StageSnapshot(
    string Id, string Name, int Attempt, PipelineStatus Status,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, DateTimeOffset? ApprovalSince,
    string Description, IReadOnlyList<string> Jobs)
{
    public string? TimelineRecordId { get; init; }
    public int CompletedJobs { get; init; }
    public int TotalJobs { get; init; }
}

public sealed record RunSnapshot(
    PipelineReference Pipeline, int Id, string Number, string Branch, PipelineStatus Status,
    DateTimeOffset QueuedAt, DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt,
    IReadOnlyList<StageSnapshot> Stages)
{
    public Guid? GitRepositoryId { get; init; }

    [JsonIgnore]
    public string Key => $"{Pipeline.Key}/{Id}";

    [JsonIgnore]
    public bool IsActive => Status is PipelineStatus.Queued or PipelineStatus.Running or PipelineStatus.WaitingForApproval
        || (Status == PipelineStatus.Unknown && FinishedAt is null);
}

public enum NewerRunScope { None, SameBranch, SamePipeline }

public sealed record RunCleanup(PipelineStatus? Status = PipelineStatus.Succeeded, NewerRunScope NewerRun = NewerRunScope.SameBranch,
    bool HideDeletedBranches = true)
{
    public void Validate()
    {
        if ((Status is PipelineStatus status && !Enum.IsDefined(status)) || !Enum.IsDefined(NewerRun))
        {
            throw new ArgumentException("Select a supported run status and newer-run scope.");
        }
    }
}

public sealed record Watch(PipelineReference Pipeline, int? RunId = null, string Branch = "")
{
    public bool Enabled { get; init; } = true;
    public DateTimeOffset? Checkpoint { get; init; }
    public IReadOnlyList<RunSnapshot> Runs { get; init; } = [];
    public RunCleanup Cleanup { get; init; } = new();
    public int? VisibleRunLimit { get; init; }
    public IReadOnlyDictionary<int, DateTimeOffset> DismissedRuns { get; init; } = new Dictionary<int, DateTimeOffset>();
    public IReadOnlyList<RunSnapshot> NewerRuns { get; init; } = [];
    public DateTimeOffset? NewerRunsCheckedAt { get; init; }
    public IReadOnlyList<MissingBranch> MissingBranches { get; init; } = [];
    public RunSnapshot? LatestStartedOnOtherBranch { get; init; }
    [JsonIgnore]
    public string Key => $"{Pipeline.Key}/{RunId?.ToString() ?? "pipeline"}";

    public void ValidateVisibleRunLimit()
    {
        if (VisibleRunLimit is not null && (RunId is not null || VisibleRunLimit <= 0))
        {
            throw new ArgumentException("A pipeline run limit must be a positive whole number and can only be set for a pipeline.");
        }
    }
}

public sealed record MissingBranch(Guid RepositoryId, string Name);

public sealed record MonitorPreferences
{
    public bool DarkTheme { get; init; } = true;
    public bool AlwaysOnTop { get; init; }
    public bool ShowInTaskbar { get; init; } = true;
    public bool ShowHoverButton { get; init; } = true;
    public double? HoverButtonLeft { get; init; }
    public double? HoverButtonTop { get; init; }
    public double OpacityPercent { get; init; } = 100;
    public string NotificationChannel { get; init; } = "Windows notification";
    public int ActivePollSeconds { get; init; } = 15;
    public int IdlePollSeconds { get; init; } = 60;

    public void Validate()
    {
        if (HoverButtonLeft.HasValue != HoverButtonTop.HasValue ||
            (HoverButtonLeft is double left && !double.IsFinite(left)) ||
            (HoverButtonTop is double top && !double.IsFinite(top)))
        {
            throw new ArgumentException("Hover button coordinates must be a pair of finite numbers.");
        }
        if (ActivePollSeconds is < 5 or > 3600 || IdlePollSeconds is < 5 or > 3600)
        {
            throw new ArgumentException("Polling intervals must be between 5 and 3600 seconds.");
        }
        if (!double.IsFinite(OpacityPercent) || OpacityPercent is < 20 or > 100)
        {
            throw new ArgumentException("Opacity must be between 20 and 100 percent.");
        }
        if (NotificationChannel is not ("Windows notification" or "In-app popup"))
        {
            throw new ArgumentException("Select a supported notification channel.");
        }
    }
}

public sealed record MonitorState
{
    public int Version { get; init; } = 1;
    public MonitorPreferences Preferences { get; init; } = new();
    public IReadOnlyList<Watch> Watches { get; init; } = [];
    public IReadOnlyList<string> NotifiedEvents { get; init; } = [];
}

public sealed record MonitorEvent(string Key, string Title, string Message);
public sealed record WatchHealth(string Key, DateTimeOffset? LastSuccess, string? Error, DateTimeOffset NextPoll);
public sealed record MonitorUpdate(MonitorState State, IReadOnlyList<WatchHealth> Health, IReadOnlyList<MonitorEvent> Events, DateTimeOffset ObservedAt);
public sealed record SearchPage(IReadOnlyList<PipelineReference> Pipelines, string? ContinuationToken);
public sealed record ResolvedPipeline(PipelineReference Pipeline, int? RunId);

public interface IPipelineProvider
{
    Task ValidateAccessAsync(string organization, string project, string token, CancellationToken cancellationToken);
    Task<SearchPage> SearchAsync(string organization, string project, string query, string? continuationToken, CancellationToken cancellationToken);
    Task<ResolvedPipeline> ResolveAsync(string link, CancellationToken cancellationToken);
    Task<IReadOnlyList<RunSnapshot>> ListRunsAsync(PipelineReference pipeline, DateTimeOffset? since, CancellationToken cancellationToken);
    Task<RunSnapshot> GetRunAsync(PipelineReference pipeline, int runId, CancellationToken cancellationToken);
    Task<bool> BranchExistsAsync(PipelineReference pipeline, Guid repositoryId, string branch, CancellationToken cancellationToken);
}

public interface ICredentialStore
{
    Task<string> ReadAsync(string organization, CancellationToken cancellationToken);
    Task SaveAsync(string organization, string token, CancellationToken cancellationToken);
    Task DeleteAsync(string organization, CancellationToken cancellationToken);
}

public interface IMonitorStateStore
{
    Task<MonitorState> LoadAsync(CancellationToken cancellationToken);
    Task SaveAsync(MonitorState state, CancellationToken cancellationToken);
}

public sealed class ProviderException(string message, TimeSpan? retryAfter = null) : Exception(message)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
