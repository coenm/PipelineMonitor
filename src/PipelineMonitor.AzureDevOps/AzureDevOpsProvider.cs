namespace PipelineMonitor.AzureDevOps;

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PipelineMonitor.Core;

public sealed class AzureDevOpsProvider(HttpClient http, ICredentialStore credentials, TimeProvider clock) : IPipelineProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task ValidateAccessAsync(string organization, string project, string token, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        ApiResponse response = await GetAsync(organization, project, "_apis/build/definitions?$top=1&processType=2", cancellationToken, token);
        ReadArray(response.Body, "value").ToArray();
    }

    public async Task<SearchPage> SearchAsync(string organization, string project, string query, string? continuationToken, CancellationToken cancellationToken)
    {
        if (query.Trim().Length < 2)
        {
            throw new ArgumentException("Enter at least two characters to search for a pipeline.");
        }
        string path = $"_apis/build/definitions?processType=2&$top=50&name={Uri.EscapeDataString($"*{query.Trim()}*")}";
        if (continuationToken is not null)
        {
            path += $"&continuationToken={Uri.EscapeDataString(continuationToken)}";
        }
        ApiResponse response = await GetAsync(organization, project, path, cancellationToken);
        return new(ReadArray(response.Body, "value").Select(item => ReadDefinition(item, organization, project)).ToArray(), response.ContinuationToken);
    }

    public async Task<ResolvedPipeline> ResolveAsync(string link, CancellationToken cancellationToken)
    {
        AzureDevOpsLink parsed = AzureDevOpsLink.Parse(link);
        int definitionId;
        if (parsed.RunId is int runId)
        {
            ApiResponse build = await GetAsync(parsed.Organization, parsed.Project, $"_apis/build/builds/{runId}", cancellationToken);
            definitionId = ReadId(ReadObject(build.Body, "definition"), "id");
            if (parsed.DefinitionId is int supplied && supplied != definitionId)
            {
                throw new ArgumentException("The pipeline ID and run ID in this link do not match.");
            }
        }
        else
        {
            definitionId = parsed.DefinitionId!.Value;
        }
        ApiResponse response = await GetAsync(parsed.Organization, parsed.Project, $"_apis/build/definitions/{definitionId}", cancellationToken);
        if (!response.Body.TryGetProperty("process", out JsonElement process) ||
            !process.TryGetProperty("type", out JsonElement type) || !type.TryGetInt32(out int processType) || processType != 2)
        {
            throw new ProviderException("Only YAML pipelines are supported; this definition is not a YAML pipeline.");
        }
        PipelineReference pipeline = ReadDefinition(response.Body, parsed.Organization, parsed.Project);
        if (pipeline.DefinitionId != definitionId)
        {
            throw new ProviderException("Azure DevOps returned a different pipeline than requested.");
        }
        return new(pipeline, parsed.RunId);
    }

    public async Task<IReadOnlyList<RunSnapshot>> ListRunsAsync(PipelineReference pipeline, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        string path = $"_apis/build/builds?definitions={pipeline.DefinitionId}&$top=50&queryOrder=queueTimeDescending";
        if (since is DateTimeOffset from)
        {
            path += $"&minTime={Uri.EscapeDataString(from.ToString("O", CultureInfo.InvariantCulture))}";
        }
        var builds = await ReadBuildPagesAsync(pipeline, path, since is null, cancellationToken);
        // Active runs can have been queued before the checkpoint, including during downtime.
        foreach (string status in new[] { "notStarted", "inProgress", "postponed", "cancelling" })
        {
            builds.AddRange(await ReadBuildPagesAsync(pipeline,
                $"_apis/build/builds?definitions={pipeline.DefinitionId}&$top=50&statusFilter={status}", false, cancellationToken));
        }
        if (since is DateTimeOffset finishedSince)
        {
            builds.AddRange(await ReadBuildPagesAsync(pipeline,
                $"_apis/build/builds?definitions={pipeline.DefinitionId}&$top=50&queryOrder=finishTimeDescending&statusFilter=completed&minTime={Uri.EscapeDataString(finishedSince.ToString("O", CultureInfo.InvariantCulture))}",
                false, cancellationToken));
        }
        return builds.DistinctBy(run => run.Id).ToArray();
    }

    public async Task<bool> BranchExistsAsync(PipelineReference pipeline, Guid repositoryId, string branch, CancellationToken cancellationToken)
    {
        if (!branch.StartsWith("refs/heads/", StringComparison.Ordinal))
        {
            throw new ArgumentException("Only Git branch refs can be checked.", nameof(branch));
        }
        string path = $"_apis/git/repositories/{repositoryId:D}/refs?filter={Uri.EscapeDataString(branch["refs/".Length..])}";
        var tokens = new HashSet<string>();
        string? token = null;
        do
        {
            ApiResponse response = await GetAsync(pipeline.Organization, pipeline.ProjectId ?? pipeline.Project,
                path + (token is null ? "" : $"&continuationToken={Uri.EscapeDataString(token)}"), cancellationToken);
            if (ReadArray(response.Body, "value").Any(item => ReadString(item, "name") == branch))
            {
                return true;
            }
            token = response.ContinuationToken;
            if (token is not null && (!tokens.Add(token) || tokens.Count > 1000))
            {
                throw new ProviderException("Azure DevOps branch pagination did not terminate.");
            }
        }
        while (token is not null);
        return false;
    }

    public async Task<RunSnapshot> GetRunAsync(PipelineReference pipeline, int runId, CancellationToken cancellationToken)
    {
        ApiResponse build = await GetAsync(pipeline.Organization, pipeline.Project, $"_apis/build/builds/{runId}", cancellationToken);
        RunSnapshot run = ReadBuild(build.Body, pipeline);
        if (run.Id != runId)
        {
            throw new ProviderException("Azure DevOps returned a different run than requested.");
        }
        if (run.Status == PipelineStatus.Queued)
        {
            return run;
        }
        ApiResponse timeline = await GetAsync(pipeline.Organization, pipeline.Project, $"_apis/build/builds/{runId}/timeline", cancellationToken);
        List<TimelineRecord> records = ReadTimeline(timeline.Body);
        var timelines = new Queue<Guid>(records.Where(record => record.Details is not null).Select(record => record.Details!.Id));
        var visited = new HashSet<Guid>();
        while (timelines.TryDequeue(out Guid id))
        {
            if (!visited.Add(id))
            {
                continue;
            }
            if (visited.Count > 64)
            {
                throw new ProviderException("This run has too many nested timelines to safely load.");
            }
            ApiResponse nested = await GetAsync(pipeline.Organization, pipeline.Project, $"_apis/build/builds/{runId}/timeline/{id:D}", cancellationToken);
            List<TimelineRecord> children = ReadTimeline(nested.Body);
            records.AddRange(children);
            foreach (TimelineRecord child in children.Where(record => record.Details is not null))
            {
                timelines.Enqueue(child.Details!.Id);
            }
        }
        IReadOnlyList<StageSnapshot> stages = MapStages(records);
        return run with
        {
            Stages = stages,
            Status = run.IsActive && stages.Any(stage => stage.Status == PipelineStatus.WaitingForApproval)
                ? PipelineStatus.WaitingForApproval : run.Status,
        };
    }

    private async Task<List<RunSnapshot>> ReadBuildPagesAsync(PipelineReference pipeline, string path, bool firstPageOnly, CancellationToken cancellationToken)
    {
        var runs = new List<RunSnapshot>();
        var tokens = new HashSet<string>();
        string? token = null;
        do
        {
            ApiResponse response = await GetAsync(pipeline.Organization, pipeline.Project,
                path + (token is null ? string.Empty : $"&continuationToken={Uri.EscapeDataString(token)}"), cancellationToken);
            runs.AddRange(ReadArray(response.Body, "value").Select(item => ReadBuild(item, pipeline)));
            token = response.ContinuationToken;
            if (token is not null && (!tokens.Add(token) || tokens.Count > 1000))
            {
                throw new ProviderException("Azure DevOps pagination did not terminate. No checkpoint was advanced.");
            }
        }
        while (!firstPageOnly && token is not null);
        return runs;
    }

    private async Task<ApiResponse> GetAsync(string organization, string project, string path, CancellationToken cancellationToken, string? token = null)
    {
        Uri uri = AzureDevOpsLink.ProjectUri(organization, project, path + (path.Contains('?') ? "&" : "?") + "api-version=7.1");
        token ??= await credentials.ReadAsync(AzureDevOpsLink.NormalizeOrganization(organization), cancellationToken);
        ValidateToken(token);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($":{token}")));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                TimeSpan? retry = response.Headers.RetryAfter?.Delta;
                if (response.Headers.RetryAfter?.Date is DateTimeOffset date)
                {
                    retry = date - clock.GetUtcNow();
                }
                if (retry is not null && retry < TimeSpan.FromSeconds(1))
                {
                    retry = TimeSpan.FromSeconds(1);
                }
                throw response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => new ProviderException("Azure DevOps rejected the PAT. It may be invalid or expired."),
                    HttpStatusCode.Forbidden => new ProviderException(path.StartsWith("_apis/git/", StringComparison.Ordinal)
                        ? "Access denied. Check the PAT Code (Read) scope and repository permissions."
                        : "Access denied. Check the PAT Build (Read) scope and project/pipeline permissions."),
                    HttpStatusCode.NotFound => new ProviderException("The requested Azure DevOps resource was not found or is inaccessible."),
                    HttpStatusCode.TooManyRequests => new ProviderException("Azure DevOps rate limit reached.", retry ?? TimeSpan.FromMinutes(1)),
                    HttpStatusCode.ServiceUnavailable => new ProviderException("Azure DevOps is temporarily unavailable.", retry),
                    _ when (int)response.StatusCode is >= 300 and < 400 => new ProviderException("Azure DevOps redirected the request. Redirects are blocked to protect the PAT."),
                    _ => new ProviderException($"Azure DevOps returned HTTP {(int)response.StatusCode}."),
                };
            }
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ProviderException("Azure DevOps returned an invalid JSON response.");
            }
            string? continuation = response.Headers.TryGetValues("x-ms-continuationtoken", out IEnumerable<string>? values)
                ? values.SingleOrDefault() : null;
            return new(document.RootElement.Clone(), string.IsNullOrWhiteSpace(continuation) ? null : continuation);
        }
        catch (HttpRequestException)
        {
            throw new ProviderException("Unable to reach Azure DevOps. Check the network connection.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException("The Azure DevOps request timed out.");
        }
        catch (JsonException)
        {
            throw new ProviderException("Azure DevOps returned malformed or incomplete JSON.");
        }
    }

    private static void ValidateToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Any(char.IsControl))
        {
            throw new ArgumentException("Enter a non-empty personal access token without line breaks.");
        }
    }

    private static PipelineReference ReadDefinition(JsonElement definition, string organization, string project)
    {
        string? projectId = null;
        if (definition.ValueKind != JsonValueKind.Object)
        {
            throw new ProviderException("The API response contains an invalid pipeline definition.");
        }
        if (definition.TryGetProperty("project", out JsonElement projectObject) && projectObject.ValueKind == JsonValueKind.Object)
        {
            project = ReadString(projectObject, "name");
            projectId = OptionalString(projectObject, "id");
        }
        return new(AzureDevOpsLink.NormalizeOrganization(organization), project, ReadId(definition, "id"), ReadString(definition, "name"))
        {
            ProjectId = projectId,
        };
    }

    private static RunSnapshot ReadBuild(JsonElement build, PipelineReference pipeline)
    {
        if (ReadId(ReadObject(build, "definition"), "id") != pipeline.DefinitionId)
        {
            throw new ProviderException("Azure DevOps returned a run from an unexpected pipeline.");
        }
        DateTimeOffset? queued = ReadDate(build, "queueTime");
        if (queued is null)
        {
            throw new ProviderException("The run is missing its queue time.");
        }
        if (OptionalString(build, "status") == "completed" && ReadDate(build, "finishTime") is null)
        {
            throw new ProviderException("The completed run has no finish time yet. It will be retried.");
        }
        Guid? repositoryId = build.TryGetProperty("repository", out JsonElement repository) &&
            OptionalString(repository, "type") == "TfsGit" &&
            Guid.TryParse(OptionalString(repository, "id"), out Guid gitId) ? gitId : null;
        return new(pipeline, ReadId(build, "id"), ReadString(build, "buildNumber"), ReadString(build, "sourceBranch"),
            MapStatus(OptionalString(build, "status"), OptionalString(build, "result")), queued.Value,
            ReadDate(build, "startTime"), ReadDate(build, "finishTime"), []) { GitRepositoryId = repositoryId };
    }

    public static PipelineStatus MapStatus(string? state, string? result)
    {
        if (state == "completed")
        {
            return result switch
            {
                "succeeded" => PipelineStatus.Succeeded,
                "partiallySucceeded" or "succeededWithIssues" => PipelineStatus.SucceededWithIssues,
                "failed" => PipelineStatus.Failed,
                "canceled" or "abandoned" => PipelineStatus.Cancelled,
                "skipped" => PipelineStatus.Skipped,
                _ => PipelineStatus.Unknown,
            };
        }
        return state switch
        {
            "inProgress" or "cancelling" => PipelineStatus.Running,
            "notStarted" or "pending" or "postponed" => PipelineStatus.Queued,
            _ => PipelineStatus.Unknown,
        };
    }

    private static List<TimelineRecord> ReadTimeline(JsonElement body)
    {
        try
        {
            List<TimelineRecord> records = ReadArray(body, "records")
                .Select(record => record.Deserialize<TimelineRecord>(JsonOptions) ?? throw new JsonException()).ToList();
            if (records.Any(record => string.IsNullOrWhiteSpace(record.Id) || string.IsNullOrWhiteSpace(record.Type)))
            {
                throw new JsonException();
            }
            return records;
        }
        catch (JsonException)
        {
            throw new ProviderException("Azure DevOps returned an incomplete timeline.");
        }
    }

    private static IReadOnlyList<StageSnapshot> MapStages(List<TimelineRecord> all)
    {
        var records = all.GroupBy(record => record.Id).ToDictionary(group => group.Key, group => group.MaxBy(record => record.Attempt)!);
        TimelineRecord[] stages = records.Values.Where(record => record.Type == "Stage")
            .GroupBy(record => record.Identifier ?? record.Id)
            .Select(group => group.MaxBy(record => record.Attempt)!).OrderBy(record => record.Order).ToArray();
        return stages.Select(stage =>
        {
            TimelineRecord[] children = records.Values.Where(record => IsDescendant(record, stage.Id, records)).ToArray();
            TimelineRecord[] jobs = children.Where(record => record.Type == "Job")
                .GroupBy(record => record.Identifier ?? record.Id)
                .Select(group => group.MaxBy(record => record.Attempt)!).ToArray();
            TimelineRecord[] approvals = children.Where(record => record.Type == "Checkpoint.Approval" && record.State == "inProgress").ToArray();
            bool awaitingApproval = approvals.Length > 0;
            string[] issues = children.Append(stage).SelectMany(record => record.Issues ?? []).Select(issue => $"{issue.Type}: {issue.Message}").Take(20).ToArray();
            string description = issues.Length > 0 ? string.Join(Environment.NewLine, issues)
                : "No timeline issues reported. Open Azure DevOps for complete logs and check details.";
            if (children.Any(record => record.Task?.Name == "ManualValidation" && record.State == "inProgress"))
            {
                description += "\nA ManualValidation task is active. Review it in Azure DevOps.";
            }
            return new StageSnapshot(stage.Identifier ?? stage.Id, stage.Name ?? stage.Type, stage.Attempt,
                awaitingApproval ? PipelineStatus.WaitingForApproval : MapStatus(stage.State, stage.Result),
                stage.StartTime, stage.FinishTime, approvals.Select(record => record.StartTime).Min(),
                description, jobs.Select(record => $"{record.Name}: {MapStatus(record.State, record.Result)} (attempt {record.Attempt})").ToArray())
            {
                TimelineRecordId = stage.Id,
                CompletedJobs = jobs.Count(record => record.State == "completed"),
                TotalJobs = jobs.Length,
            };
        }).ToArray();
    }

    private static bool IsDescendant(TimelineRecord record, string parentId, Dictionary<string, TimelineRecord> records)
    {
        var visited = new HashSet<string>();
        string? current = record.ParentId;
        while (current is not null)
        {
            if (current == parentId)
            {
                return true;
            }
            if (!visited.Add(current))
            {
                throw new ProviderException("The timeline contains a circular parent relationship.");
            }
            current = records.TryGetValue(current, out TimelineRecord? parent) ? parent.ParentId : null;
        }
        return false;
    }

    private static IEnumerable<JsonElement> ReadArray(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray() : throw new ProviderException($"The API response is missing the {name} array.");

    private static JsonElement ReadObject(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Object
            ? value : throw new ProviderException($"The API response is missing the {name} object.");

    private static string ReadString(JsonElement item, string name) =>
        OptionalString(item, name) ?? throw new ProviderException($"The API response is missing {name}.");

    private static string? OptionalString(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int ReadId(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int id) && id > 0
            ? id : throw new ProviderException($"The API response has no valid {name}.");

    private static DateTimeOffset? ReadDate(JsonElement item, string name)
    {
        string? value = OptionalString(item, name);
        if (value is null)
        {
            return null;
        }
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date)
            ? date : throw new ProviderException($"The API response has an invalid {name}.");
    }

    private sealed record ApiResponse(JsonElement Body, string? ContinuationToken);
    private sealed record TimelineDetails(Guid Id);
    private sealed record TimelineIssue(string? Type, string? Message);
    private sealed record TimelineTask(string? Name);
    private sealed record TimelineRecord
    {
        public string Id { get; init; } = "";
        public string? ParentId { get; init; }
        public string? Identifier { get; init; }
        public string? Name { get; init; }
        public string Type { get; init; } = "";
        public string? State { get; init; }
        public string? Result { get; init; }
        public int Attempt { get; init; } = 1;
        public int Order { get; init; }
        public DateTimeOffset? StartTime { get; init; }
        public DateTimeOffset? FinishTime { get; init; }
        public TimelineDetails? Details { get; init; }
        public TimelineTask? Task { get; init; }
        public List<TimelineIssue>? Issues { get; init; }
    }
}
