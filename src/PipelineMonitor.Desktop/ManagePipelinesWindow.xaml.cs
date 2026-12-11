namespace PipelineMonitor.Desktop;

using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using PipelineMonitor.Core;
using PipelineMonitor.Desktop.ViewModels;

public partial class ManagePipelinesWindow : Window
{
    private readonly MonitorViewModel _monitor;
    private readonly ManagePipelinesViewModel _viewModel;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _busy;
    public Watch? SelectionToAdd { get; private set; }

    public ManagePipelinesWindow(MonitorViewModel monitor)
    {
        _monitor = monitor;
        _viewModel = new(monitor);
        InitializeComponent();
        DataContext = _viewModel;
        Loaded += OnReload;
        Closed += (_, _) => _lifetime.Cancel();
    }

    private async void OnReload(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        await _viewModel.ReloadAsync(_lifetime.Token);
        Message.Text = _viewModel.Items.Count == 0 ? "No monitored pipelines. Add a pipeline to get started." : "Select a pipeline or run to manage it.";
    });

    private async void OnSave(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        await _viewModel.SaveAsync(_lifetime.Token);
        Message.Text = "Monitoring settings saved.";
    });

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (_busy || _viewModel.SelectedItem is not ManagedPipeline selected)
        {
            return;
        }
        if (MessageBox.Show(this, $"Stop following this selection?\n\n{selected.Name}\n{selected.Project}\n{selected.Scope}\n\nNothing is deleted in Azure DevOps.",
            "Remove monitored selection", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }
        await RunAsync(async () =>
        {
            await _viewModel.RemoveAsync(_lifetime.Token);
            Message.Text = "Selection removed from monitoring.";
        });
    }

    private async void OnAdd(object sender, RoutedEventArgs e)
    {
        Window dialog = _monitor.IsDemo ? new AddPipelineWindow(_monitor) : new AddDevOpsPipelineWindow(_monitor, "");
        dialog.Owner = this;
        dialog.ShowDialog();
        if (dialog is AddDevOpsPipelineWindow { SelectionToAdd: Watch selection })
        {
            SelectionToAdd = selection;
            Close();
            return;
        }
        await RunAsync(() => _viewModel.ReloadAsync(_lifetime.Token));
    }

    private async Task RunAsync(Func<Task> operation)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        Editor.IsEnabled = false;
        AddButton.IsEnabled = false;
        ReloadButton.IsEnabled = false;
        Message.Text = "Working...";
        try
        {
            await operation();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            Message.Text = exception.Message;
            _monitor.ReportBackendError(exception.Message);
        }
        finally
        {
            _busy = false;
            Editor.IsEnabled = true;
            AddButton.IsEnabled = true;
            ReloadButton.IsEnabled = true;
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
