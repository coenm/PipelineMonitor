namespace PipelineMonitor.Desktop;

using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using PipelineMonitor.Core;
using PipelineMonitor.Desktop.ViewModels;

public partial class NewerRunsWindow : Window
{
    private readonly MonitorViewModel _monitor;
    private readonly string _originalWatch;
    private bool _saving;

    public NewerRunsWindow(MonitorViewModel monitor, PipelineViewModel row)
    {
        _monitor = monitor;
        _originalWatch = row.PinnedWatchKey ?? throw new ArgumentException("Select a pinned run.", nameof(row));
        InitializeComponent();
        DataContext = row;
    }

    private async void OnAdd(object sender, RoutedEventArgs e) => await SaveAsync(false);
    private async void OnReplace(object sender, RoutedEventArgs e) => await SaveAsync(true);

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel |= _saving;
    }

    private async Task SaveAsync(bool replace)
    {
        if (Runs.SelectedItem is not RunSnapshot run)
        {
            Message.Text = "Select a newer run first.";
            return;
        }
        _saving = true;
        Actions.IsEnabled = Runs.IsEnabled = false;
        try
        {
            await _monitor.FollowNewerRunAsync(_originalWatch, run.Id, replace, CancellationToken.None);
        }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            Message.Text = exception.Message;
            _monitor.ReportBackendError(exception.Message);
            return;
        }
        finally
        {
            _saving = false;
            Actions.IsEnabled = Runs.IsEnabled = true;
        }
        Close();
    }
}
