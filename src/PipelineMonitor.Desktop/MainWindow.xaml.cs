namespace PipelineMonitor.Desktop;

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PipelineMonitor.Core;
using PipelineMonitor.Desktop.ViewModels;

public partial class MainWindow : Window
{
    private readonly MonitorViewModel _viewModel;
    private readonly IBrowserService _browser;
    private readonly WindowMousePassthrough _mousePassthrough;
    private readonly OverlayActivationWindow _activationWindow;
    private GlobalActivationHotkey? _activationHotkey;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _hoverExitTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _stageClickTimer = new() { Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime) };
    private (string RunKey, string StageKey)? _pendingStage;
    private readonly Stopwatch _clock = new();
    private TimeSpan _lastTick;
    private double _opacityTarget = 1;
    private bool _exitRequested;
    private readonly CancellationTokenSource _lifetime = new();
    private Task _refreshTask = Task.CompletedTask;
    private Task _addTask = Task.CompletedTask;
    private Task _topmostSaveTask = Task.CompletedTask;
    private bool _exiting;

    public MainWindow(MonitorViewModel viewModel, IBrowserService browser)
    {
        _viewModel = viewModel;
        _browser = browser;
        InitializeComponent();
        _activationWindow = new(viewModel);
        _mousePassthrough = new(this, _activationWindow.ActivationButton,
            () => _activationWindow.IsVisible && !_activationWindow.IsDragging,
            () => _viewModel.UpdateWindowInteraction(IsActive, true, true), _viewModel.ReportBackendError);
        _activationWindow.MouseEnter += OnWindowInteractionChanged;
        _activationWindow.MouseLeave += OnWindowInteractionChanged;
        _hoverExitTimer.Tick += (_, _) => { _hoverExitTimer.Stop(); UpdateWindowInteraction(); };
        DataContext = viewModel;
        viewModel.PropertyChanged += OnViewModelChanged;
        _timer.Tick += OnTick;
        _stageClickTimer.Tick += OnStageClickElapsed;
        Loaded += OnLoaded;
        Closed += OnClosed;
        Closing += OnClosing;
        Activated += OnWindowInteractionChanged;
        Deactivated += OnWindowInteractionChanged;
        MouseEnter += OnWindowInteractionChanged;
        MouseLeave += OnWindowInteractionChanged;
        StateChanged += OnWindowInteractionChanged;
        IsVisibleChanged += (_, _) => { UpdateActivationWindow(); UpdateWindowInteraction(); };
        SourceInitialized += (_, _) => _mousePassthrough.Update(_viewModel.IsInteractive);
        SizeChanged += (_, _) => _viewModel.UpdateViewport(ActualWidth, ActualHeight);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _clock.Start();
        _timer.Start();
        UpdateWindowInteraction();
        AnimateOpacity();
        _refreshTask = _viewModel.InitializeAsync(_lifetime.Token);
        await _refreshTask;
        _activationHotkey ??= new(this, ShowAndActivate, _viewModel.ReportBackendError);
        UpdateActivationWindow();
        if (_activationWindow.IsVisible)
        {
            _activationWindow.Place(this);
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        TimeSpan now = _clock.Elapsed;
        _viewModel.Tick(now - _lastTick);
        _lastTick = now;
        if (_refreshTask.IsCompleted)
        {
            _refreshTask = _viewModel.RefreshAsync(_lifetime.Token);
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MonitorViewModel.ShowHoverButton) or nameof(MonitorViewModel.AlwaysOnTop))
        {
            UpdateActivationWindow();
        }
        if (e.PropertyName == nameof(MonitorViewModel.IsDarkTheme))
        {
            Theme.Apply(Application.Current.Resources, _viewModel.IsDarkTheme);
        }
        else if (e.PropertyName == nameof(MonitorViewModel.TargetOpacity))
        {
            AnimateOpacity();
        }
        else if (e.PropertyName == nameof(MonitorViewModel.IsInteractive))
        {
            _mousePassthrough.Update(_viewModel.IsInteractive);
        }
        else if (e.PropertyName == nameof(MonitorViewModel.ShowInTaskbar))
        {
            Dispatcher.BeginInvoke(new Action(() => _mousePassthrough.Update(_viewModel.IsInteractive)));
        }
    }

    private void OnWindowInteractionChanged(object? sender, EventArgs e)
    {
        UpdateActivationWindow();
        _hoverExitTimer.Stop();
        if (e is MouseEventArgs && !IsMouseOver && !_activationWindow.IsMouseOver && _viewModel.IsInteractive)
        {
            // Allow travel from a detached button to the monitor without crossing a passive gap.
            _hoverExitTimer.Start();
            return;
        }
        UpdateWindowInteraction();
    }

    private void UpdateWindowInteraction()
    {
        bool pointerOverWindow = IsVisible && WindowState != WindowState.Minimized && _mousePassthrough.IsPointerOver(this);
        bool pointerOverButton = _activationWindow.IsVisible && _mousePassthrough.IsPointerOver(_activationWindow.ActivationButton);
        _viewModel.UpdateWindowInteraction(IsVisible && IsActive, pointerOverWindow || pointerOverButton,
            pointerOverButton && !_activationWindow.IsDragging &&
            Mouse.LeftButton == MouseButtonState.Released && Mouse.RightButton == MouseButtonState.Released &&
            Mouse.MiddleButton == MouseButtonState.Released);
        _mousePassthrough.Update(_viewModel.IsInteractive);
    }

    private void UpdateActivationWindow()
    {
        if (!IsLoaded)
        {
            return;
        }
        if (IsVisible && WindowState != WindowState.Minimized && _viewModel.AlwaysOnTop && _viewModel.ShowHoverButton)
        {
            if (!_activationWindow.IsVisible)
            {
                _activationWindow.Owner = this;
                _activationWindow.Show();
                _activationWindow.Place(this);
                Dispatcher.BeginInvoke(new Action(() => _mousePassthrough.Update(_viewModel.IsInteractive)));
            }
        }
        else
        {
            _activationWindow.Hide();
        }
    }

    private async void OnTopmostClick(object sender, RoutedEventArgs e)
    {
        TopmostToggle.IsEnabled = false;
        try
        {
            _topmostSaveTask = _viewModel.SaveAlwaysOnTopAsync(CancellationToken.None);
            await _topmostSaveTask;
        }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            _viewModel.ReportBackendError($"Always on top could not be saved: {exception.Message}");
        }
        finally
        {
            TopmostToggle.IsEnabled = true;
        }
    }

    private void AnimateOpacity()
    {
        double target = _viewModel.TargetOpacity;
        if (_opacityTarget == target)
        {
            return;
        }

        _opacityTarget = target;
        var animation = new DoubleAnimation(Opacity, target, TimeSpan.FromMilliseconds(500))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.HoldEnd,
        };
        BeginAnimation(OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _timer.Stop();
        _hoverExitTimer.Stop();
        _mousePassthrough.Dispose();
        _activationHotkey?.Dispose();
        _activationWindow.Close();
        _stageClickTimer.Stop();
        _lifetime.Cancel();
        _clock.Stop();
        _viewModel.PropertyChanged -= OnViewModelChanged;
        BeginAnimation(OpacityProperty, null);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _stageClickTimer.Stop();
        _pendingStage = null;
        if (!_exitRequested)
        {
            e.Cancel = true;
            Hide();
        }
    }

    public void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    public void OpenPreferences()
    {
        ShowAndActivate();
        new PreferencesWindow(_viewModel) { Owner = this }.ShowDialog();
    }

    public async void ExitApplication()
    {
        if (_exiting)
        {
            return;
        }
        _exiting = true;
        _timer.Stop();
        _lifetime.Cancel();
        await _refreshTask;
        await _addTask;
        await _activationWindow.PendingSave;
        try
        {
            await _topmostSaveTask;
        }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            _viewModel.ReportBackendError($"Always on top could not be saved: {exception.Message}");
        }
        _exitRequested = true;
        Close();
    }

    private void OnPreferences(object sender, RoutedEventArgs e) => OpenPreferences();

    private void OnAddPipeline(object sender, RoutedEventArgs e)
    {
        OpenAddPipeline();
    }

    private void OnManagePipelines(object sender, RoutedEventArgs e)
    {
        var dialog = new ManagePipelinesWindow(_viewModel) { Owner = this };
        dialog.ShowDialog();
        if (dialog.SelectionToAdd is Watch selection)
        {
            AddSelection(selection);
        }
    }

    private void OpenAddPipeline(string text = "")
    {
        Window dialog = _viewModel.IsDemo ? new AddPipelineWindow(_viewModel, text) : new AddDevOpsPipelineWindow(_viewModel, text);
        dialog.Owner = this;
        dialog.ShowDialog();
        if (dialog is AddDevOpsPipelineWindow { SelectionToAdd: Watch selection })
        {
            AddSelection(selection);
        }
    }

    private void AddSelection(Watch selection)
    {
        Task addition = _viewModel.AddSelectionAsync(selection, _lifetime.Token);
        _addTask = _addTask.IsCompletedSuccessfully ? addition : Task.WhenAll(_addTask, addition);
    }

    private void OnOpenRun(object sender, RoutedEventArgs e) => OpenRun(_viewModel.SelectedPipeline);

    private async void OnRunLimit(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PipelineGroupViewModel { PipelineWatchKey: string key } group })
        {
            return;
        }
        var dialog = new RunLimitWindow(group) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        try
        {
            await _viewModel.SetVisibleRunLimitAsync(key, dialog.Limit, _lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            _viewModel.ReportBackendError($"Could not save the run limit: {exception.Message}");
        }
    }

    private void OnRunRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PipelineViewModel row } element)
        {
            return;
        }
        bool animate = row.AnimateArrival;
        row.AnimateArrival = false;
        if (!SystemParameters.ClientAreaAnimation)
        {
            return;
        }
        if (animate)
        {
            row.ArrivalAnimationStartedAt ??= Stopwatch.GetTimestamp();
        }
        if (row.ArrivalAnimationStartedAt is not long startedAt)
        {
            return;
        }
        TimeSpan elapsed = Stopwatch.GetElapsedTime(startedAt);
        TimeSpan duration = TimeSpan.FromSeconds(10);
        if (elapsed >= duration)
        {
            row.ArrivalAnimationStartedAt = null;
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var animation = new DoubleAnimationUsingKeyFrames
        {
            FillBehavior = FillBehavior.Stop,
            KeyFrames =
            {
                new EasingDoubleKeyFrame(0.95, TimeSpan.FromMilliseconds(130), new CubicEase { EasingMode = EasingMode.EaseOut }),
                new EasingDoubleKeyFrame(0.28, TimeSpan.FromSeconds(1.65), ease),
                new EasingDoubleKeyFrame(0.78, TimeSpan.FromSeconds(3.05), ease),
                new EasingDoubleKeyFrame(0.23, TimeSpan.FromSeconds(4.75), ease),
                new EasingDoubleKeyFrame(0.59, TimeSpan.FromSeconds(6.2), ease),
                new EasingDoubleKeyFrame(0, duration, ease),
            },
        };
        var clock = (AnimationClock)animation.CreateClock(true);
        element.ApplyAnimationClock(OpacityProperty, clock);
        clock.Controller!.SeekAlignedToLastTick(elapsed, TimeSeekOrigin.BeginTime);
    }

    private void OnNewerRuns(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PipelineViewModel { HasNewerRuns: true } row })
        {
            new NewerRunsWindow(_viewModel, row) { Owner = this }.ShowDialog();
        }
    }

    private void OnRunDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || sender is not ListBoxItem row ||
            row.DataContext is not PipelineViewModel pipeline)
        {
            return;
        }
        for (DependencyObject? source = e.OriginalSource as DependencyObject; source is not null && source != row;)
        {
            if (source is ButtonBase)
            {
                return;
            }
            source = source is Visual ? VisualTreeHelper.GetParent(source)
                : (source as FrameworkContentElement)?.Parent;
        }
        e.Handled = true;
        OpenRun(pipeline);
    }

    private void OnStageClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: StageViewModel stage })
        {
            PipelineViewModel? run = _viewModel.VisiblePipelines.FirstOrDefault(run => run.Stages.Contains(stage));
            if (run is null)
            {
                _viewModel.ReportBackendError("The selected stage is no longer visible. Select it again.");
                return;
            }
            _pendingStage = (run.Key, stage.Key);
            _stageClickTimer.Stop();
            _stageClickTimer.Start();
        }
    }

    private void OnStageClickElapsed(object? sender, EventArgs e)
    {
        _stageClickTimer.Stop();
        if (_pendingStage is not { } selection)
        {
            return;
        }
        _pendingStage = null;
        StageViewModel? stage = _viewModel.VisiblePipelines.FirstOrDefault(run => run.Key == selection.RunKey)?
            .Stages.FirstOrDefault(stage => stage.Key == selection.StageKey);
        if (stage is null)
        {
            _viewModel.ReportBackendError("The selected stage is no longer visible. Select it again.");
            return;
        }
        _viewModel.SelectStageCommand.Execute(stage);
    }

    private void OnStageDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || sender is not Button { DataContext: StageViewModel stage })
        {
            return;
        }
        e.Handled = true;
        _stageClickTimer.Stop();
        _pendingStage = null;
        if (stage.BrowserLink is not Uri link)
        {
            _viewModel.ReportBackendError("The stage link is unavailable. Refresh the live run to load its timeline.");
            return;
        }
        OpenBrowser(link);
    }

    private void OpenRun(PipelineViewModel? pipeline)
    {
        if (pipeline?.BrowserLink is Uri link)
        {
            OpenBrowser(link);
        }
    }

    private void OpenBrowser(Uri link)
    {
        try
        {
            _browser.Open(link);
        }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            _viewModel.ReportBackendError(exception.Message);
        }
    }

    private async void OnDismissRun(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PipelineViewModel { CanDismiss: true } run } button)
        {
            return;
        }
        button.SetCurrentValue(IsEnabledProperty, false);
        try
        {
            await _viewModel.DismissRunAsync(run, _lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            _viewModel.ReportBackendError($"Could not remove the run: {exception.Message}");
        }
        finally
        {
            button.GetBindingExpression(IsEnabledProperty)?.UpdateTarget();
        }
    }

    private async void OnRemoveWatch(object sender, RoutedEventArgs e)
    {
        PipelineViewModel? selected = (sender as Button)?.DataContext as PipelineViewModel ?? _viewModel.SelectedPipeline;
        if (selected is not null)
        {
            await RemoveSelectionAsync(selected.PinnedWatchKey ?? selected.Group.PipelineWatchKey, selected.RemoveLabel,
                selected.IsPinned
                    ? $"Stop following '{selected.Name} {selected.RunNumber}' specifically?\n\nThe run may remain visible if its pipeline is followed."
                    : $"Stop following '{selected.Name}' and its future runs?\n\nExplicitly pinned runs remain monitored.");
        }
    }

    private async void OnRemovePipelineGroup(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PipelineGroupViewModel group })
        {
            await RemoveSelectionAsync(group.PipelineWatchKey, "Stop following pipeline",
                $"Stop following '{group.Name}' and its future runs?\n\nExplicitly pinned runs remain monitored.");
        }
    }

    private async Task RemoveSelectionAsync(string? key, string title, string message)
    {
        if (key is null)
        {
            _viewModel.ReportBackendError("This selection is no longer monitored. Refresh the view.");
            return;
        }
        if (MessageBox.Show(this, message + "\nNothing is deleted in Azure DevOps.",
            title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }
        try
        {
            await _viewModel.RemoveSelectionAsync(key, _lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            _viewModel.ReportBackendError(exception.Message);
        }
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _viewModel.Engine?.RequestRefresh();

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnTitleControlsMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnTitleDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            OnMaximize(sender, e);
        }
        else
        {
            DragMove();
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = ReadDroppedLink(e.Data) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (ReadDroppedLink(e.Data) is string text)
        {
            OpenAddPipeline(text);
        }

        e.Handled = true;
    }

    private static string? ReadDroppedLink(IDataObject data)
    {
        foreach (string format in new[] { "UniformResourceLocatorW", "UniformResourceLocator", DataFormats.UnicodeText, DataFormats.Text })
        {
            if (data.GetDataPresent(format))
            {
                object value = data.GetData(format);
                if (value is string text)
                {
                    return text.TrimEnd('\0');
                }
                if (value is MemoryStream stream)
                {
                    return (format.EndsWith('W') ? Encoding.Unicode : Encoding.UTF8).GetString(stream.ToArray()).TrimEnd('\0');
                }
            }
        }
        return null;
    }
}
