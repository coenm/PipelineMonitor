namespace PipelineMonitor.Desktop.Tests;

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.AccessControl;
using System.Threading.Tasks;
using PipelineMonitor.Core;
using PipelineMonitor.Desktop.Storage;
using Xunit;

public sealed class StorageTests
{
    [Fact]
    public async Task Dpapi_ShouldEncryptReplaceDelete_AndRejectDamagedCiphertext()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"PipelineMonitor-test-{Guid.NewGuid():N}");
        try
        {
            var files = new PrivateFileStore(directory);
            var credentials = new DpapiCredentialStore(files);
            var cancellation = TestContext.Current.CancellationToken;
            await credentials.SaveAsync("sample", "synthetic-first-token", cancellation);
            Assert.True(new DirectoryInfo(directory).GetAccessControl().AreAccessRulesProtected);
            string path = Assert.Single(Directory.GetFiles(directory));
            byte[] encrypted = await File.ReadAllBytesAsync(path, cancellation);
            Assert.DoesNotContain("synthetic-first-token", Encoding.UTF8.GetString(encrypted));
            Assert.Equal("synthetic-first-token", await credentials.ReadAsync("SAMPLE", cancellation));
            await credentials.SaveAsync("sample", "synthetic-replacement-token", cancellation);
            Assert.Equal("synthetic-replacement-token", await credentials.ReadAsync("sample", cancellation));
            await File.WriteAllBytesAsync(path, [1, 2, 3], cancellation);
            await Assert.ThrowsAsync<ProviderException>(() => credentials.ReadAsync("sample", cancellation));
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(path, cancellation));
            await credentials.DeleteAsync("sample", cancellation);
            Assert.Empty(Directory.GetFiles(directory));
            await Assert.ThrowsAsync<ProviderException>(() => credentials.ReadAsync("sample", cancellation));
        }

        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [Fact]
    public async Task CredentialWriteFailure_ShouldSurfaceWithoutCreatingPlaintextFallback()
    {
        string path = Path.Combine(Path.GetTempPath(), $"PipelineMonitor-test-{Guid.NewGuid():N}");
        try
        {
            await File.WriteAllTextAsync(path, "blocking file", TestContext.Current.CancellationToken);
            var credentials = new DpapiCredentialStore(new PrivateFileStore(path));
            await Assert.ThrowsAnyAsync<IOException>(() => credentials.SaveAsync("sample", "synthetic-test-token", TestContext.Current.CancellationToken));
            Assert.Equal("blocking file", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task State_ShouldRoundTripSelectionsCheckpointsAndSettings_AndNeverReplaceCorruptInput()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"PipelineMonitor-test-{Guid.NewGuid():N}");
        try
        {
            var files = new PrivateFileStore(directory);
            var store = new JsonMonitorStateStore(files);
            var cancellation = TestContext.Current.CancellationToken;
            Assert.Empty((await store.LoadAsync(cancellation)).Watches);
            var state = new MonitorState
            {
                Preferences = new() { ShowInTaskbar = false, ActivePollSeconds = 17,
                    ShowHoverButton = false, HoverButtonLeft = -150, HoverButtonTop = 250 },
                Watches = [new(FakePipelineProvider.Pipeline) { Enabled = false, Checkpoint = new TestClock().Now,
                    Cleanup = new(PipelineStatus.WaitingForApproval, NewerRunScope.SamePipeline, false), VisibleRunLimit = 12,
                    DismissedRuns = new System.Collections.Generic.Dictionary<int, DateTimeOffset> { [101] = new TestClock().Now } }],
                NotifiedEvents = ["test-event"],
            };
            var stage = new StageSnapshot("deploy", "Deploy", 2, PipelineStatus.Running, null, null, null, "", [])
            {
                TimelineRecordId = "stage-attempt-two", CompletedJobs = 1, TotalJobs = 6,
            };
            state = state with
            {
                Watches = [state.Watches[0] with { Runs = [FakePipelineProvider.Run() with { Stages = [stage] }] }],
            };
            await store.SaveAsync(state, cancellation);
            MonitorState loaded = await store.LoadAsync(cancellation);
            Assert.False(loaded.Preferences.ShowInTaskbar);
            Assert.Equal(17, loaded.Preferences.ActivePollSeconds);
            Assert.False(loaded.Preferences.ShowHoverButton);
            Assert.Equal(-150, loaded.Preferences.HoverButtonLeft);
            Assert.Equal(250, loaded.Preferences.HoverButtonTop);
            Assert.Equal(state.Watches[0].Checkpoint, loaded.Watches[0].Checkpoint);
            Assert.Equal(state.Watches[0].Cleanup, loaded.Watches[0].Cleanup);
            Assert.Equal(state.Watches[0].VisibleRunLimit, loaded.Watches[0].VisibleRunLimit);
            Assert.Equal(state.Watches[0].DismissedRuns[101], loaded.Watches[0].DismissedRuns[101]);
            Assert.Equal("test-event", Assert.Single(loaded.NotifiedEvents));
            Assert.Single(loaded.Watches[0].Runs);
            StageSnapshot loadedStage = Assert.Single(loaded.Watches[0].Runs[0].Stages);
            Assert.Equal(stage.TimelineRecordId, loadedStage.TimelineRecordId);
            Assert.Equal(1, loadedStage.CompletedJobs);
            Assert.Equal(6, loadedStage.TotalJobs);
            Assert.False(loaded.Watches[0].Enabled);
            Assert.Single(Directory.GetFiles(directory));
            string path = Path.Combine(directory, "monitor.json");
            await File.WriteAllTextAsync(path, "{broken", cancellation);
            using var engine = new MonitorEngine(new FakePipelineProvider(), store, new TestClock());
            await Assert.ThrowsAsync<InvalidDataException>(() => engine.InitializeAsync(cancellation));
            await Assert.ThrowsAsync<InvalidOperationException>(() => engine.AddAsync(new(FakePipelineProvider.Pipeline), cancellation));
            Assert.Equal("{broken", await File.ReadAllTextAsync(path, cancellation));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
