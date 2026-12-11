namespace PipelineMonitor.Core;

public static class RunVisibility
{
    public static DateTimeOffset Cutoff(DateTimeOffset now) => now.AddDays(-30);

    public static bool IsNewer(RunSnapshot candidate, RunSnapshot run) =>
        candidate.QueuedAt > run.QueuedAt || (candidate.QueuedAt == run.QueuedAt && candidate.Id > run.Id);

    public static IReadOnlyList<RunSnapshot> VisibleRuns(Watch watch, DateTimeOffset now)
    {
        RunSnapshot[] retained = watch.Runs.Where(run => run.QueuedAt >= Cutoff(now)).ToArray();
        if (watch.RunId is not null)
        {
            return retained;
        }

        var missing = watch.MissingBranches.ToHashSet();
        RunSnapshot[] existing = retained.Where(run => !watch.Cleanup.HideDeletedBranches ||
            run.GitRepositoryId is not Guid repositoryId || !missing.Contains(new(repositoryId, run.Branch))).ToArray();
        RunSnapshot? latestStarted = retained.Where(run => run.StartedAt is not null)
            .MaxBy(run => (run.QueuedAt, run.Id));
        if (watch.LatestStartedOnOtherBranch is { } other && other.QueuedAt >= Cutoff(now) &&
            (latestStarted is null || IsNewer(other, latestStarted)))
        {
            latestStarted = other;
        }
        var latestStartedByBranch = existing.Where(run => run.StartedAt is not null).GroupBy(run => run.Branch)
            .ToDictionary(group => group.Key, group => group.MaxBy(run => (run.QueuedAt, run.Id))!);
        IEnumerable<RunSnapshot> visible = existing.Where(run =>
        {
            if (watch.DismissedRuns.ContainsKey(run.Id))
            {
                return false;
            }
            RunCleanup rule = watch.Cleanup;
            bool hasCriteria = rule.Status is not null || rule.NewerRun != NewerRunScope.None;
            if (!hasCriteria || (rule.Status is PipelineStatus status && run.Status != status))
            {
                return true;
            }
            RunSnapshot? newer = rule.NewerRun == NewerRunScope.SameBranch
                ? latestStartedByBranch.GetValueOrDefault(run.Branch) : latestStarted;
            return rule.NewerRun != NewerRunScope.None && (newer is null || !IsNewer(newer, run));
        });
        return watch.VisibleRunLimit is int limit
            ? visible.OrderByDescending(run => run.QueuedAt).ThenByDescending(run => run.Id).Take(limit).ToArray()
            : visible.ToArray();
    }
}
