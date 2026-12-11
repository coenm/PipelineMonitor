namespace PipelineMonitor.Desktop.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PipelineMonitor.Core;

internal sealed class TestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2026-11-30T09:00:00Z");
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(int seconds = 61) => Now = Now.AddSeconds(seconds);
}

internal sealed class MemoryStateStore : IMonitorStateStore
{
    public MonitorState State { get; set; } = new();
    public Exception? SaveFailure { get; set; }
    public Task<MonitorState> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(State);
    public Task SaveAsync(MonitorState state, CancellationToken cancellationToken)
    {
        if (SaveFailure is not null)
        {
            return Task.FromException(SaveFailure);
        }
        State = state;
        return Task.CompletedTask;
    }
}

internal sealed class FakePipelineProvider : IPipelineProvider
{
    public static PipelineReference Pipeline { get; } = new("sample", "demo", 12, "Commerce API");
    public List<RunSnapshot> Runs { get; set; } = [];
    public ProviderException? Error { get; set; }
    public int ListCalls { get; private set; }
    public int DetailCalls { get; private set; }
    public TaskCompletionSource? ListGate { get; set; }
    public TaskCompletionSource? ListStarted { get; set; }
    public int? ResolvedRunId { get; set; }
    public HashSet<string> DeletedBranches { get; } = [];
    public ProviderException? BranchError { get; set; }

    public Task ValidateAccessAsync(string organization, string project, string token, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task<SearchPage> SearchAsync(string organization, string project, string query, string? continuationToken, CancellationToken cancellationToken) =>
        Task.FromResult(new SearchPage([Pipeline], null));
    public Task<ResolvedPipeline> ResolveAsync(string link, CancellationToken cancellationToken) =>
        Task.FromResult(new ResolvedPipeline(Pipeline, ResolvedRunId));
    public async Task<IReadOnlyList<RunSnapshot>> ListRunsAsync(PipelineReference pipeline, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        ListCalls++;
        ListStarted?.TrySetResult();
        if (ListGate is not null)
        {
            await ListGate.Task.WaitAsync(cancellationToken);
        }
        if (Error is not null)
        {
            throw Error;
        }
        return Runs.Where(run => run.Pipeline.Key == pipeline.Key).ToArray();
    }
    public Task<RunSnapshot> GetRunAsync(PipelineReference pipeline, int runId, CancellationToken cancellationToken)
    {
        DetailCalls++;
        if (Error is not null)
        {
            throw Error;
        }
        return Task.FromResult(Runs.Single(run => run.Id == runId && run.Pipeline.Key == pipeline.Key));
    }

        public Task<bool> BranchExistsAsync(PipelineReference pipeline, Guid repositoryId, string branch, CancellationToken cancellationToken) =>
            BranchError is null ? Task.FromResult(!DeletedBranches.Contains(branch)) : Task.FromException<bool>(BranchError);

    public static RunSnapshot Run(int id = 100, PipelineStatus status = PipelineStatus.Running, string branch = "refs/heads/main") =>
        new(Pipeline, id, id.ToString(), branch, status, DateTimeOffset.Parse("2026-11-30T08:00:00Z"),
            DateTimeOffset.Parse("2026-11-30T08:01:00Z"), null, []);
}
