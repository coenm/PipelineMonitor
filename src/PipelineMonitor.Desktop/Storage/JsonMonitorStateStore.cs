namespace PipelineMonitor.Desktop.Storage;

using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PipelineMonitor.AzureDevOps;
using PipelineMonitor.Core;

public sealed class JsonMonitorStateStore(PrivateFileStore files) : IMonitorStateStore
{
    private const int MaxStateBytes = 16 * 1024 * 1024;

    public async Task<MonitorState> LoadAsync(CancellationToken cancellationToken)
    {
        string path = Path.Combine(files.DirectoryPath, "monitor.json");
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxStateBytes)
            {
                throw new InvalidDataException("The monitoring state exceeds the 16 MB safety limit.");
            }
            MonitorState state = await JsonSerializer.DeserializeAsync<MonitorState>(stream, cancellationToken: cancellationToken)
                ?? throw new InvalidDataException("The monitoring state is empty.");
            if (state.Version != 1 || state.Preferences is null || state.Watches is null || state.NotifiedEvents is null)
            {
                throw new InvalidDataException("The monitoring state is invalid or uses an unsupported version. It has not been overwritten.");
            }
            state.Preferences.Validate();
            foreach (Watch watch in state.Watches)
            {
                if (watch is null || watch.Pipeline is null || watch.Runs is null || watch.Branch is null ||
                    watch.Cleanup is null || watch.NewerRuns is null || watch.MissingBranches is null || watch.DismissedRuns is null ||
                    watch.Pipeline.DefinitionId <= 0 || watch.RunId is <= 0 ||
                    watch.Runs.Concat(watch.NewerRuns).Any(run => run is null || run.Pipeline is null || run.Stages is null || run.Id <= 0) ||
                    watch.MissingBranches.Any(branch => branch is null || string.IsNullOrEmpty(branch.Name)))
                {
                    throw new InvalidDataException("The stored pipeline selection is invalid. It has not been overwritten.");
                }
                watch.Cleanup.Validate();
                watch.ValidateVisibleRunLimit();
                AzureDevOpsLink.NormalizeOrganization(watch.Pipeline.Organization);
                AzureDevOpsLink.ValidateProject(watch.Pipeline.Project);
            }
            return state;
        }
        catch (FileNotFoundException)
        {
            return new();
        }
        catch (DirectoryNotFoundException)
        {
            return new();
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The monitoring state is unreadable. It has not been overwritten.", exception);
        }
    }

    public Task SaveAsync(MonitorState state, CancellationToken cancellationToken)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(state);
        if (data.Length > MaxStateBytes)
        {
            throw new InvalidDataException("The monitoring state exceeds the 16 MB safety limit. Remove unused selections to continue.");
        }
        return files.WriteAsync("monitor.json", data, cancellationToken);
    }
}
