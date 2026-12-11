namespace PipelineMonitor.Desktop;

using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PipelineMonitor.Core;
using PipelineMonitor.Desktop.ViewModels;

public partial class AddDevOpsPipelineWindow : Window
{
    private readonly AddDevOpsPipelineViewModel _viewModel;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private bool _busy;
    public Watch? SelectionToAdd { get; private set; }

    public AddDevOpsPipelineWindow(MonitorViewModel monitor, string initialQuery)
    {
        _viewModel = new(monitor, initialQuery);
        InitializeComponent();
        DataContext = _viewModel;
        _debounce.Tick += OnSearch;
        Closed += (_, _) =>
        {
            _debounce.Stop();
            _lifetime.Cancel();
        };
        Loaded += async (_, _) =>
        {
            if (initialQuery.Length > 0)
            {
                await SearchAsync(false);
            }
        };
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e)
    {
        _debounce.Stop();
        if (IsLoaded)
        {
            _debounce.Start();
        }
    }

    private async void OnSearch(object? sender, EventArgs e)
    {
        _debounce.Stop();
        await SearchAsync(false);
    }

    private Task SearchAsync(bool more) => RunAsync(async () =>
    {
        await _viewModel.SearchAsync(more, _lifetime.Token);
        Message.Text = _viewModel.Matches.Count == 0 ? "No matching YAML pipelines found." : "Choose pipeline monitoring or select a specific run.";
    });

    private async void OnMore(object sender, RoutedEventArgs e) => await SearchAsync(true);
    private async void OnLoadRuns(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        await _viewModel.LoadRunsAsync(_lifetime.Token);
        Message.Text = "Select a run from the list. For an older run, paste its URL.";
    });

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }
        try
        {
            SelectionToAdd = _viewModel.GetSelection();
            Close();
        }
        catch (ArgumentException exception)
        {
            Message.Text = exception.Message;
        }
    }

    private async Task RunAsync(Func<Task> operation)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        SearchInputs.IsEnabled = false;
        Results.IsEnabled = false;
        AddButton.IsEnabled = false;
        Message.Text = "Working...";
        try
        {
            await operation();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            Message.Text = exception.Message;
        }
        finally
        {
            _busy = false;
            SearchInputs.IsEnabled = true;
            Results.IsEnabled = true;
            AddButton.IsEnabled = true;
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
