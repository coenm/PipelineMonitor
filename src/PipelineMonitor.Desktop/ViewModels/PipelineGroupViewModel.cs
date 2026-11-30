namespace PipelineMonitor.Desktop.ViewModels;

public sealed class PipelineGroupViewModel(string key, string name, string project) : ObservableObject
{
    private bool _isExpanded = true;

    public string Key { get; } = key;
    public string Name { get; } = name;
    public string Project { get; } = project;
    public string? PipelineWatchKey { get; init; }
    public bool FollowsPipeline => PipelineWatchKey is not null;
    public string ScopeLabel { get; init; } = "Pinned runs";
    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }
}
