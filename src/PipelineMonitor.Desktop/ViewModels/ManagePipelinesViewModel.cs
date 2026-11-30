namespace PipelineMonitor.Desktop.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public sealed record ManagedPipeline(string Key, string Name, string Project, string Scope, string Branch, bool Enabled, bool CanEditBranch)
{
    public string Summary => $"{Scope} / {(Enabled ? "Monitoring" : "Paused")}";
}

public sealed class ManagePipelinesViewModel(MonitorViewModel monitor) : ObservableObject
{
    private IReadOnlyList<ManagedPipeline> _items = [];
    private ManagedPipeline? _selectedItem;
    private string _branch = string.Empty;
    private bool _enabled;

    public bool IsLive => monitor.IsLive;
    public IReadOnlyList<ManagedPipeline> Items { get => _items; private set => SetProperty(ref _items, value); }
    public string CountLabel => $"{Items.Count} monitored selection(s)";
    public bool HasSelection => SelectedItem is not null;
    public bool CanEditBranch => IsLive && SelectedItem?.CanEditBranch == true;
    public string Branch { get => _branch; set => SetProperty(ref _branch, value); }
    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }

    public ManagedPipeline? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetProperty(ref _selectedItem, value))
            {
                Branch = value?.Branch ?? "";
                Enabled = value?.Enabled ?? false;
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(CanEditBranch));
            }
        }
    }

    public async Task ReloadAsync(CancellationToken cancellationToken)
    {
        string? key = SelectedItem?.Key;
        await monitor.ReloadSelectionsAsync(cancellationToken);
        Items = monitor.GetManagementEntries();
        SelectedItem = Items.FirstOrDefault(item => item.Key == key) ?? Items.FirstOrDefault();
        OnPropertyChanged(nameof(CountLabel));
    }

    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        ManagedPipeline selected = SelectedItem ?? throw new ArgumentException("Select a pipeline or run first.");
        if (monitor.Engine is null)
        {
            throw new InvalidOperationException("Editing monitoring settings is available in live mode.");
        }
        await monitor.Engine.UpdateWatchAsync(selected.Key, Branch, Enabled, cancellationToken);
        await ReloadAsync(cancellationToken);
    }

    public async Task RemoveAsync(CancellationToken cancellationToken)
    {
        ManagedPipeline selected = SelectedItem ?? throw new ArgumentException("Select a pipeline or run first.");
        if (monitor.Engine is not null)
        {
            await monitor.Engine.RemoveAsync(selected.Key, cancellationToken);
        }
        else
        {
            await monitor.RemovePipelineAsync(selected.Key, cancellationToken);
        }
        await ReloadAsync(cancellationToken);
    }
}
