namespace PipelineMonitor.Desktop.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using PipelineMonitor.AzureDevOps;
using PipelineMonitor.Core;
using Xunit;

public sealed class AzureDevOpsProviderTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
    private const string BuildJson = """
        {"id":100,"buildNumber":"20261130.1","sourceBranch":"refs/heads/main","status":"inProgress",
        "queueTime":"2026-11-30T08:00:00Z","startTime":"2026-11-30T08:01:00Z","definition":{"id":12}}
        """;

    [Fact]
    public async Task BranchLookup_ShouldNotTreatAPrefixMatchOrAccessErrorAsEvidenceOfDeletion()
    {
        var repository = Guid.NewGuid();
        int calls = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            Assert.Contains($"/git/repositories/{repository:D}/refs?filter=heads%2Fmain", request.RequestUri!.AbsoluteUri);
            HttpResponseMessage response = ++calls switch
            {
                1 => Json("""{"value":[{"name":"refs/heads/main-extra"}]}"""),
                2 => Json("""{"value":[{"name":"refs/heads/main"}]}"""),
                3 => Json("""{"value":[{"name":"refs/heads/main-extra"}]}"""),
                _ => new(HttpStatusCode.Forbidden),
            };
            if (calls == 1)
            {
                response.Headers.Add("x-ms-continuationtoken", "next");
            }
            return Task.FromResult(response);
        }));
        var provider = new AzureDevOpsProvider(http, new TestCredentials(), new TestClock());
        Assert.True(await provider.BranchExistsAsync(FakePipelineProvider.Pipeline, repository, "refs/heads/main", Cancellation));
        Assert.False(await provider.BranchExistsAsync(FakePipelineProvider.Pipeline, repository, "refs/heads/main", Cancellation));
        await Assert.ThrowsAsync<ProviderException>(() =>
            provider.BranchExistsAsync(FakePipelineProvider.Pipeline, repository, "refs/heads/main", Cancellation));
    }

    [Theory]
    [InlineData("https://dev.azure.com/Org/My%20Project/_build?definitionId=12", "org", "My Project", 12, null)]
    [InlineData("https://org.visualstudio.com/DefaultCollection/demo/_build/results?buildId=100&view=results", "org", "demo", null, 100)]
    [InlineData("https://org.visualstudio.com/demo/_build?definitionId=12", "org", "demo", 12, null)]
    public void Links_ShouldNormalizeSupportedHosts(string text, string organization, string project, int? definition, int? run)
    {
        AzureDevOpsLink link = AzureDevOpsLink.Parse(text);
        Assert.Equal(organization, link.Organization);
        Assert.Equal(project, link.Project);
        Assert.Equal(definition, link.DefinitionId);
        Assert.Equal(run, link.RunId);
    }

    [Theory]
    [InlineData("http://dev.azure.com/org/demo/_build?definitionId=1")]
    [InlineData("https://dev.azure.com.evil.example/org/demo/_build?definitionId=1")]
    [InlineData("https://org.visualstudio.com.evil.example/demo/_build?definitionId=1")]
    [InlineData("https://user:password@dev.azure.com/org/demo/_build?definitionId=1")]
    [InlineData("https://dev.azure.com:123/org/demo/_build?definitionId=1")]
    [InlineData("https://dev.azure.com/org/demo/_build?definitionId=1&definitionId=2")]
    [InlineData("https://dev.azure.com/org/demo/_build?buildId=-1")]
    [InlineData("https://dev.azure.com/org/demo/_build")]
    [InlineData("https://dev.azure.com/org/a%2fb/_build?definitionId=1")]
    public void Links_ShouldRejectUntrustedOrAmbiguousInput(string text) =>
        Assert.Throws<ArgumentException>(() => AzureDevOpsLink.Parse(text));

    [Fact]
    public async Task Search_ShouldFilterServerSide_UsePagination_AndScopeAuthenticationToTheRequest()
    {
        var requests = new List<string>();
        using var http = new HttpClient(new Handler((request, _) =>
        {
            requests.Add(request.RequestUri!.AbsoluteUri);
            Assert.Equal("dev.azure.com", request.RequestUri.Host);
            Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
            Assert.Equal(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(":synthetic-test-token")), request.Headers.Authorization?.Parameter);
            HttpResponseMessage response = Json("""{"value":[{"id":12,"name":"Commerce API","project":{"name":"demo"}}]}""");
            if (requests.Count == 1)
            {
                response.Headers.Add("x-ms-continuationtoken", "a&b");
            }
            return Task.FromResult(response);
        }));
        var provider = new AzureDevOpsProvider(http, new TestCredentials(), new TestClock());
        SearchPage first = await provider.SearchAsync("sample", "demo", "Commerce API", null, Cancellation);
        SearchPage second = await provider.SearchAsync("sample", "demo", "Commerce API", first.ContinuationToken, Cancellation);
        Assert.Single(second.Pipelines);
        Assert.Contains("processType=2", requests[0]);
        Assert.Contains("name=%2ACommerce%20API%2A", requests[0]);
        Assert.Contains("continuationToken=a%26b", requests[1]);
        Assert.Null(http.DefaultRequestHeaders.Authorization);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.SearchAsync("sample", "demo", "", null, Cancellation));
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task Resolve_ShouldValidateRunDefinitionAndRejectClassicPipelines()
    {
        using var http = new HttpClient(new Handler((request, _) => Task.FromResult(
            Json(request.RequestUri!.AbsolutePath.EndsWith("builds/100", StringComparison.Ordinal)
                ? BuildJson : """{"id":12,"name":"Commerce","process":{"type":1}}"""))));
        var provider = new AzureDevOpsProvider(http, new TestCredentials(), new TestClock());
        await Assert.ThrowsAsync<ArgumentException>(() => provider.ResolveAsync("https://dev.azure.com/sample/demo/_build?buildId=100&definitionId=13", Cancellation));
        ProviderException error = await Assert.ThrowsAsync<ProviderException>(() => provider.ResolveAsync("https://dev.azure.com/sample/demo/_build?buildId=100", Cancellation));
        Assert.Contains("YAML", error.Message);
    }

    [Theory]
    [InlineData("completed", "succeeded", PipelineStatus.Succeeded)]
    [InlineData("completed", "partiallySucceeded", PipelineStatus.SucceededWithIssues)]
    [InlineData("completed", "succeededWithIssues", PipelineStatus.SucceededWithIssues)]
    [InlineData("completed", "failed", PipelineStatus.Failed)]
    [InlineData("completed", "canceled", PipelineStatus.Cancelled)]
    [InlineData("completed", "skipped", PipelineStatus.Skipped)]
    [InlineData("new-status", null, PipelineStatus.Unknown)]
    [InlineData("inProgress", null, PipelineStatus.Running)]
    public void Status_ShouldDistinguishWarningsAndUnknowns(string state, string? result, PipelineStatus expected) =>
        Assert.Equal(expected, AzureDevOpsProvider.MapStatus(state, result));

    [Fact]
    public async Task Timeline_ShouldKeepParallelStages_LatestAttempt_AndOnlyExplicitApprovals()
    {
        const string timeline = """
            {"records":[
              {"id":"old","identifier":"deploy","name":"Deploy","type":"Stage","attempt":1,"state":"completed","result":"failed"},
              {"id":"new","identifier":"deploy","name":"Deploy","type":"Stage","attempt":2,"state":"pending","order":2},
              {"id":"test","name":"Tests","type":"Stage","state":"inProgress","order":1},
              {"id":"job","parentId":"test","name":"Unit tests","type":"Job","state":"inProgress"},
              {"id":"check","parentId":"new","type":"Checkpoint","state":"inProgress","details":{"id":"00000000-0000-0000-0000-000000000001"}},
              {"id":"unstarted","parentId":"test","type":"Checkpoint.Approval","state":"pending"}
            ]}
            """;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(Json(path.EndsWith("timeline", StringComparison.Ordinal) ? timeline
                : path.Contains("/timeline/", StringComparison.Ordinal) ? """
                    {"records":[{"id":"approval","parentId":"check","type":"Checkpoint.Approval","state":"inProgress","startTime":"2026-11-30T08:50:00Z"}]}
                    """ : BuildJson));
        }));
        var provider = new AzureDevOpsProvider(http, new TestCredentials(), new TestClock());
        RunSnapshot run = await provider.GetRunAsync(FakePipelineProvider.Pipeline, 100, Cancellation);
        Assert.Equal(PipelineStatus.WaitingForApproval, run.Status);
        Assert.Equal(2, run.Stages.Count);
        Assert.Equal(PipelineStatus.Running, run.Stages[0].Status);
        Assert.Single(run.Stages[0].Jobs);
        Assert.Equal(2, run.Stages[1].Attempt);
        Assert.Equal(DateTimeOffset.Parse("2026-11-30T08:50:00Z"), run.Stages[1].ApprovalSince);
    }

    [Theory]
    [InlineData("inProgress", null, 1)]
    [InlineData("completed", "failed", 2)]
    [InlineData("completed", "skipped", 2)]
    [InlineData("completed", "canceled", 2)]
    public async Task Timeline_ShouldCountLatestJobsWithinStage_AndPreserveItsRecordId(string state, string? result, int completed)
    {
        string timeline = $$"""
            {"records":[
              {"id":"stage-record","identifier":"DeployD","type":"Stage","state":"inProgress"},
              {"id":"phase","parentId":"stage-record","type":"Phase","state":"inProgress"},
              {"id":"done","parentId":"phase","type":"Job","state":"completed","result":"succeeded"},
              {"id":"old-job","identifier":"infra","parentId":"phase","type":"Job","attempt":1,"state":"completed","result":"failed"},
              {"id":"retry","identifier":"infra","parentId":"phase","type":"Job","attempt":2,"state":"{{state}}","result":"{{result}}"},
              {"id":"pending1","parentId":"phase","type":"Job","state":"pending"},
              {"id":"pending2","parentId":"phase","type":"Job","state":"pending"},
              {"id":"pending3","parentId":"phase","type":"Job","state":"pending"},
              {"id":"pending4","parentId":"phase","type":"Job","state":"pending"},
              {"id":"task","parentId":"retry","type":"Task","state":"completed","result":"succeeded"},
              {"id":"other-stage","type":"Stage","state":"pending"},
              {"id":"other-job","parentId":"other-stage","type":"Job","state":"completed","result":"succeeded"}
            ]}
            """;
        using var http = new HttpClient(new Handler((request, _) => Task.FromResult(
            Json(request.RequestUri!.AbsolutePath.EndsWith("timeline", StringComparison.Ordinal) ? timeline : BuildJson))));
        var provider = new AzureDevOpsProvider(http, new TestCredentials(), new TestClock());

        RunSnapshot run = await provider.GetRunAsync(FakePipelineProvider.Pipeline, 100, Cancellation);

        StageSnapshot stage = Assert.Single(run.Stages, item => item.Id == "DeployD");
        Assert.Equal("stage-record", stage.TimelineRecordId);
        Assert.Equal(6, stage.TotalJobs);
        Assert.Equal(completed, stage.CompletedJobs);
        Assert.Equal(6, stage.Jobs.Count);
        Assert.Contains(stage.Jobs, job => job.Contains("attempt 2", StringComparison.Ordinal));
    }

    [Fact]
    public void StageLink_ShouldUseTimelineRecordId_AndEscapeQueryValues()
    {
        Uri link = AzureDevOpsLink.StageBrowserUri("Org", "My Project", 100, "stage&view=results");
        Assert.Equal("https://dev.azure.com/org/My%20Project/_build/results?buildId=100&view=logs&s=stage%26view%3Dresults",
            link.AbsoluteUri);
    }

    [Fact]
    public async Task Listing_ShouldPageAndCheckBothActiveAndRecentlyFinishedRuns()
    {
        var queries = new List<string>();
        using var http = new HttpClient(new Handler((request, _) =>
        {
            string query = request.RequestUri!.Query;
            queries.Add(query);
            var response = Json($"{{\"value\":[{BuildJson}]}}");
            if (queries.Count == 1)
            {
                response.Headers.Add("x-ms-continuationtoken", "next");
            }
            return Task.FromResult(response);
        }));
        var provider = new AzureDevOpsProvider(http, new TestCredentials(), new TestClock());
        Assert.Single(await provider.ListRunsAsync(FakePipelineProvider.Pipeline, DateTimeOffset.Parse("2026-11-30T08:30:00Z"), Cancellation));
        Assert.Contains(queries, query => query.Contains("continuationToken=next", StringComparison.Ordinal));
        Assert.Contains(queries, query => query.Contains("queryOrder=finishTimeDescending", StringComparison.Ordinal));
        Assert.Contains(queries, query => query.Contains("statusFilter=inProgress", StringComparison.Ordinal) && !query.Contains("minTime", StringComparison.Ordinal));
        Assert.All(queries, query => Assert.Contains("definitions=12", query));
    }

    [Theory]
    [InlineData(401, "PAT")]
    [InlineData(403, "Access denied")]
    [InlineData(404, "not found")]
    [InlineData(302, "Redirects are blocked")]
    [InlineData(429, "rate limit")]
    public async Task HttpFailures_ShouldBeExplicit_AndNeverEchoResponseBodies(int code, string message)
    {
        int requests = 0;
        using var http = new HttpClient(new Handler((_, _) =>
        {
            requests++;
            var response = new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent("do-not-display-this-body") };
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            return Task.FromResult(response);
        }));
        var provider = new AzureDevOpsProvider(http, new TestCredentials(), new TestClock());
        ProviderException error = await Assert.ThrowsAsync<ProviderException>(() => provider.SearchAsync("sample", "demo", "commerce", null, Cancellation));
        Assert.Contains(message, error.Message);
        Assert.DoesNotContain("do-not-display", error.Message);
        Assert.Equal(1, requests);
        if (code == 429)
        {
            Assert.Equal(TimeSpan.FromSeconds(120), error.RetryAfter);
        }
    }

    [Theory]
    [InlineData("<html>Sign in</html>")]
    [InlineData("{}")]
    [InlineData("{\"value\":[null]}")]
    public async Task MalformedResponses_ShouldNotBecomeSuccessfulEmptyResults(string body)
    {
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Json(body))));
        var provider = new AzureDevOpsProvider(http, new TestCredentials(), new TestClock());
        await Assert.ThrowsAsync<ProviderException>(() => provider.SearchAsync("sample", "demo", "commerce", null, Cancellation));
    }

    [Fact]
    public async Task Timeout_ShouldBeReported_WhileCallerCancellationPropagates()
    {
        using var http = new HttpClient(new Handler((_, _) => throw new OperationCanceledException()));
        var provider = new AzureDevOpsProvider(http, new TestCredentials(), new TestClock());
        ProviderException timeout = await Assert.ThrowsAsync<ProviderException>(() => provider.SearchAsync("sample", "demo", "commerce", null, Cancellation));
        Assert.Contains("timed out", timeout.Message);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.SearchAsync("sample", "demo", "commerce", null, cancelled.Token));
    }

    [Fact]
    public async Task RepeatedContinuation_ShouldFailInsteadOfSilentlyTruncating()
    {
        int calls = 0;
        using var http = new HttpClient(new Handler((_, _) =>
        {
            calls++;
            HttpResponseMessage response = Json("{\"value\":[]}");
            response.Headers.Add("x-ms-continuationtoken", "same");
            return Task.FromResult(response);
        }));
        var provider = new AzureDevOpsProvider(http, new TestCredentials(), new TestClock());
        ProviderException error = await Assert.ThrowsAsync<ProviderException>(() =>
            provider.ListRunsAsync(FakePipelineProvider.Pipeline, new TestClock().Now, Cancellation));
        Assert.Contains("pagination", error.Message);
        Assert.Equal(2, calls);
    }

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content) };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class TestCredentials : ICredentialStore
    {
        public Task<string> ReadAsync(string organization, CancellationToken cancellationToken)
        {
            Assert.Equal("sample", organization);
            return Task.FromResult("synthetic-test-token");
        }
        public Task SaveAsync(string organization, string token, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(string organization, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
