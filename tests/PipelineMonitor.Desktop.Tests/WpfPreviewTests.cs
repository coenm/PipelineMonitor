namespace PipelineMonitor.Desktop.Tests;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using PipelineMonitor.Desktop.ViewModels;
using PipelineMonitor.Desktop.Notifications;
using PipelineMonitor.Core;
using Microsoft.Toolkit.Uwp.Notifications;
using Xunit;

public sealed class WpfPreviewTests
{
    [Fact]
    public async Task App_ShouldStartRenderAndSupportStageSearchThemeAndOpacity()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                RunApplicationCheck();
                completion.SetResult();
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
    }

    private static void RunApplicationCheck()
    {
        var app = new App { DemoMode = true };
        app.InitializeComponent();
        Exception? failure = null;
        using var bindingErrors = new BindingErrorListener();
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
        app.Startup += (_, _) => app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
        {
            try
            {
                var window = Assert.IsType<MainWindow>(app.MainWindow);
                var model = Assert.IsType<MonitorViewModel>(window.DataContext);
                var pipelineList = Assert.IsType<ListBox>(window.FindName("PipelineList"));
                var searchBox = Assert.IsType<TextBox>(window.FindName("SearchBox"));
                var details = Assert.IsType<Border>(window.FindName("DetailsPanel"));
                var topmostToggle = Assert.IsType<ToggleButton>(window.FindName("TopmostToggle"));
                var themeToggle = Assert.IsType<ToggleButton>(window.FindName("ThemeToggle"));
                window.UpdateLayout();
                Assert.True(window.IsVisible);
                model.ShowHoverButton = false;
                window.Hide();
                SendMessage(new WindowInteropHelper(window).Handle, 0x312, new IntPtr(0x504D), IntPtr.Zero);
                Flush(window);
                Assert.True(window.IsVisible);
                Assert.True(model.IsInteractive);
                model.ShowHoverButton = true;
                Assert.NotNull(window.Icon);
                var headerIcon = Assert.IsType<Image>(window.FindName("HeaderIcon"));
                Assert.Equal(256, Assert.IsAssignableFrom<BitmapSource>(headerIcon.Source).PixelWidth);
                Assert.Empty(Descendants<Slider>(window));
                Assert.Equal(6, pipelineList.Items.Count);
                Assert.False(details.IsVisible);
                Assert.True(window.ActualWidth <= 800 && window.ActualHeight <= 560);
                var lastRow = Assert.IsType<ListBoxItem>(pipelineList.ItemContainerGenerator.ContainerFromIndex(5));
                Assert.True(lastRow.ActualHeight <= 64, "Pipeline rows should stay compact.");
                Capture(window, "grouped-layout");
                Assert.True(lastRow.TranslatePoint(new Point(0, lastRow.ActualHeight), pipelineList).Y <= pipelineList.ActualHeight,
                    $"All six samples should be visible without scrolling at the default size. Last row bottom: {lastRow.TranslatePoint(new Point(0, lastRow.ActualHeight), pipelineList).Y}; available: {pipelineList.ActualHeight}; row height: {lastRow.ActualHeight}.");
                double overviewWidth = pipelineList.ActualWidth;
                Capture(window, "dark");
                VerifyStageIndicators(window);

                Button stage = Descendants<Button>(window).First(button =>
                    button.DataContext is StageViewModel { Name: "Plan", State: RunState.Failed });
                var peer = new ButtonAutomationPeer(stage);
                var invoke = Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke));
                invoke.Invoke();
                PumpFor(TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime + 50));
                Flush(window);
                Assert.Equal(RunState.Failed, model.SelectedStage?.State);
                Assert.True(details.IsVisible);
                Capture(window, "failure");

                var closeDetails = Assert.IsType<Button>(window.FindName("CloseDetailsButton"));
                var closePeer = new ButtonAutomationPeer(closeDetails);
                Assert.IsAssignableFrom<IInvokeProvider>(closePeer.GetPattern(PatternInterface.Invoke)).Invoke();
                Flush(window);
                Assert.False(details.IsVisible);
                Assert.Equal(overviewWidth, pipelineList.ActualWidth, 1);
                var themePeer = new ToggleButtonAutomationPeer(themeToggle);
                Assert.IsAssignableFrom<IToggleProvider>(themePeer.GetPattern(PatternInterface.Toggle)).Toggle();
                Flush(window);
                Assert.Equal(Color.FromRgb(241, 244, 248), Assert.IsType<SolidColorBrush>(window.Background).Color);
                Capture(window, "light");

                double originalWidth = window.Width;
                double originalHeight = window.Height;
                model.SelectStageCommand.Execute(stage.DataContext);
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                Flush(window);
                Assert.False(details.IsVisible);
                Assert.True(model.IsCompact);
                Assert.True(window.ActualWidth <= 360 && window.ActualHeight <= 240);
                Assert.True(pipelineList.ActualHeight >= 100);
                foreach (Button stageButton in Descendants<Button>(pipelineList).Where(button => button.DataContext is StageViewModel))
                {
                    Assert.False(stageButton.IsVisible);
                }
                foreach (TextBlock status in Descendants<TextBlock>(pipelineList).Where(text => text.DataContext is PipelineViewModel row && text.Text == row.StateLabel))
                {
                    Assert.True(status.IsVisible);
                    Point edge = status.TranslatePoint(new Point(status.ActualWidth, 0), pipelineList);
                    Assert.True(edge.X <= pipelineList.ActualWidth, "Compact status labels must remain inside the list.");
                }
                var titleBar = Assert.IsType<Border>(window.FindName("TitleBar"));
                var searchToolbar = Assert.IsType<Grid>(window.FindName("SearchToolbar"));
                Assert.True(titleBar.IsAncestorOf(searchToolbar));
                Assert.True(searchToolbar.IsVisible);
                foreach (Control control in Descendants<Control>(searchToolbar).Where(control => control is TextBox or ComboBox))
                {
                    Assert.True(control.ActualWidth >= 40);
                    Assert.True(control.TranslatePoint(new Point(), window).X >= 0);
                    Assert.True(control.TranslatePoint(new Point(control.ActualWidth, 0), window).X <= window.ActualWidth);
                }
                var statusBar = Assert.IsType<Border>(window.FindName("StatusBar"));
                foreach (string name in new[] { "AddPipelineButton", "ManagePipelinesButton" })
                {
                    var action = Assert.IsType<Button>(window.FindName(name));
                    Assert.True(statusBar.IsAncestorOf(action));
                    Assert.True(action.IsVisible);
                    Assert.True(action.TranslatePoint(new Point(), window).X >= 0);
                    Assert.True(action.TranslatePoint(new Point(action.ActualWidth, 0), window).X <= window.ActualWidth);
                }
                Capture(window, "minimum-size");
                window.Width = 599;
                window.Height = 360;
                Flush(window);
                Assert.True(model.IsCompact);
                window.Width = 600;
                Flush(window);
                Assert.False(model.IsCompact);
                window.Height = 359;
                Flush(window);
                Assert.False(model.IsCompact);
                Assert.True(details.IsVisible);
                Assert.Contains(Descendants<Button>(pipelineList), button => button.DataContext is StageViewModel && button.IsVisible);
                window.Height = window.MinHeight;
                Flush(window);
                Assert.False(model.IsCompact);
                Assert.Contains(Descendants<Button>(pipelineList), button => button.DataContext is StageViewModel && button.IsVisible);
                Capture(window, "short-wide");
                window.Width = originalWidth;
                window.Height = originalHeight;
                Flush(window);
                Assert.False(model.IsCompact);
                Assert.True(details.IsVisible);
                model.CloseDetailsCommand.Execute(null);

                var topmostPeer = new ToggleButtonAutomationPeer(topmostToggle);
                Assert.IsAssignableFrom<IToggleProvider>(topmostPeer.GetPattern(PatternInterface.Toggle)).Toggle();
                Flush(window);
                Assert.True(window.Topmost);
                var preferences = new PreferencesWindow(model) { Owner = window };
                preferences.Show();
                Flush(preferences);
                Assert.Equal(1, preferences.Opacity);
                var taskbarToggle = Assert.IsType<CheckBox>(preferences.FindName("TaskbarToggle"));
                var taskbarProvider = Assert.IsAssignableFrom<IToggleProvider>(
                    new CheckBoxAutomationPeer(taskbarToggle).GetPattern(PatternInterface.Toggle));
                Assert.True(window.ShowInTaskbar);
                taskbarProvider.Toggle();
                Flush(window);
                Assert.False(window.ShowInTaskbar);
                taskbarProvider.Toggle();
                Flush(window);
                Assert.True(window.ShowInTaskbar);
                PumpFor(TimeSpan.FromMilliseconds(250));
                Slider opacity = Descendants<Slider>(preferences).Single();
                var range = Assert.IsAssignableFrom<IRangeValueProvider>(
                    new SliderAutomationPeer(opacity).GetPattern(PatternInterface.RangeValue));
                model.UpdateWindowInteraction(true, false);
                range.SetValue(30);
                PumpFor(TimeSpan.FromMilliseconds(600));
                Assert.Equal(30, model.OpacityPercent);
                Assert.Equal(1, window.Opacity, 3);

                model.UpdateWindowInteraction(false, false);
                PumpFor(TimeSpan.FromMilliseconds(200));
                Assert.InRange(window.Opacity, 0.35, 0.99);
                double interruptedOpacity = window.Opacity;
                model.UpdateWindowInteraction(false, true, true);
                Assert.InRange(window.Opacity, interruptedOpacity - 0.05, interruptedOpacity + 0.05);
                PumpFor(TimeSpan.FromMilliseconds(600));
                Assert.Equal(1, window.Opacity, 3);
                model.UpdateWindowInteraction(false, true);
                PumpFor(TimeSpan.FromMilliseconds(600));
                Assert.Equal(1, window.Opacity, 3);
                model.UpdateWindowInteraction(true, false);
                PumpFor(TimeSpan.FromMilliseconds(600));
                Assert.Equal(1, window.Opacity, 3);

                range.SetValue(40);
                model.UpdateWindowInteraction(false, false);
                PumpFor(TimeSpan.FromMilliseconds(600));
                Assert.Equal(0.4, window.Opacity, 3);
                Assert.Equal(40, model.OpacityPercent);
                Assert.True(HwndSource.FromHwnd(new WindowInteropHelper(window).Handle).UsesPerPixelOpacity);
                var transparentRender = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                transparentRender.Render(window);
                var pixel = new byte[4];
                transparentRender.CopyPixels(new Int32Rect(5, 100, 1, 1), pixel, 4, 0);
                Assert.Equal(0, pixel[3]);
                Capture(window, "transparent");
                Capture(preferences, "preferences");
                preferences.Close();
                model.OpacityPercent = 100;
                PumpFor(TimeSpan.FromMilliseconds(600));
                model.AlwaysOnTop = false;

                model.ShowInTaskbar = false;
                window.Close();
                Flush(window);
                Assert.False(window.IsVisible);
                Assert.Contains(window, app.Windows.Cast<Window>());
                window.ShowAndActivate();
                Flush(window);
                Assert.True(window.IsVisible);
                Assert.False(window.ShowInTaskbar);
                window.WindowState = WindowState.Minimized;
                Flush(window);
                window.ShowAndActivate();
                Flush(window);
                Assert.Equal(WindowState.Normal, window.WindowState);
                model.ShowInTaskbar = true;

                var add = new AddPipelineWindow(model) { Owner = window };
                add.Show();
                Flush(add);
                Capture(add, "add-pipeline");
                add.Close();

                searchBox.Text = "no matches";
                Flush(window);
                Assert.Empty(pipelineList.Items.Cast<object>());
                Assert.Null(model.SelectedStage);
                Capture(window, "empty");
                searchBox.Text = string.Empty;
                model.IsDarkTheme = true;
                model.NotificationChannel = "In-app popup";
                model.PreviewNotificationCommand.Execute(null);
                Flush(window);
                Capture(window, "notification");
                if (Environment.GetEnvironmentVariable("PIPELINEMONITOR_TEST_WINDOWS_TOAST") == "1")
                {
                    VerifyHiddenWindowNotification(window);
                }
                await VerifyLiveBackendWindow(window);
                await VerifyGroupedRunsWindow(window);
                await VerifyStartupTopmostAndStatusBar(window);
                await VerifyMousePassthrough();
                Assert.Empty(bindingErrors.Errors);
                window.ExitApplication();
                Assert.Empty(app.Windows.Cast<Window>());
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                app.Shutdown();
            }
        }));

        app.Run();
        PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingErrors);
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static async Task VerifyLiveBackendWindow(Window owner)
    {
        var clock = new TestClock();
        var stage = new StageSnapshot("test", "Tests", 1, PipelineStatus.Running, clock.Now.AddMinutes(-2), null, null, "Real adapter contract, synthetic response.", ["Approval: completed", "Infrastructure: running", "API: pending", "Worker: pending", "Webhook: pending", "Python: pending"])
        {
            TimelineRecordId = "00000000-0000-0000-0000-000000000123",
            CompletedJobs = 1,
            TotalJobs = 6,
        };
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run() with { Stages = [stage] }] };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), clock);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), TestContext.Current.CancellationToken);
        var notifications = new RecordingWindowsNotifications();
        var model = new MonitorViewModel(notifications, engine, provider);
        var browser = new RecordingBrowser();
        var live = new MainWindow(model, browser) { Owner = owner };
        live.Show();
        Flush(live);
        Assert.True(model.IsLive);
        Assert.Equal("DEVOPS", model.ModeLabel);
        Assert.Single(model.VisiblePipelines);
        var list = Assert.IsType<ListBox>(live.FindName("PipelineList"));
        var row = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
        PipelineViewModel clickedRun = model.VisiblePipelines[0];
        model.SelectedPipeline = null;
        RaiseDoubleClick(row, row, MouseButton.Left);
        Assert.Equal(clickedRun.BrowserLink, Assert.Single(browser.Opened));
        RaiseDoubleClick(row, row, MouseButton.Right);
        Button stageButton = Descendants<Button>(row).Single(button => button.DataContext is StageViewModel);
        RaiseDoubleClick(row, stageButton, MouseButton.Left);
        Button removeButton = Descendants<Button>(row).Single(button => button.DataContext is PipelineViewModel);
        RaiseDoubleClick(row, removeButton, MouseButton.Left);
        Assert.Single(browser.Opened);
        var dot = Assert.IsType<StageIndicator>(stageButton.Template.FindName("Indicator", stageButton));
        Assert.Equal(1.0 / 6, dot.Progress, 6);
        Assert.True(dot.HasAnimatedProperties);
        Color incompleteRing = ReadPixel(dot, 20, 11);
        RaiseDoubleClick(stageButton, dot, MouseButton.Right);
        Assert.Single(browser.Opened);
        stageButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Flush(live);
        Assert.False(model.DetailsOpen);
        RaiseDoubleClick(stageButton, dot, MouseButton.Left);
        PumpFor(TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime + 50));
        Assert.False(model.DetailsOpen);
        Assert.Equal(2, browser.Opened.Count);
        Assert.Equal("https://dev.azure.com/sample/demo/_build/results?buildId=100&view=logs&s=00000000-0000-0000-0000-000000000123",
            browser.Opened[1].AbsoluteUri);
        stageButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        PumpFor(TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime + 50));
        Assert.Same(stageButton.DataContext, model.SelectedStage);
        Assert.True(model.DetailsOpen);
        browser.Error = new System.ComponentModel.Win32Exception("Browser unavailable");
        RaiseDoubleClick(row, row, MouseButton.Left);
        Assert.Contains("Browser unavailable", model.MonitorStatus);
        RaiseDoubleClick(stageButton, dot, MouseButton.Left);
        Assert.Contains("Browser unavailable", model.MonitorStatus);
        browser.Error = null;
        await engine.UpdateWatchAsync(engine.State.Watches[0].Key, "", false, TestContext.Current.CancellationToken);
        await model.ReloadSelectionsAsync(TestContext.Current.CancellationToken);
        Flush(live);
        Button pausedStage = Descendants<Button>(list).Single(button => button.DataContext is StageViewModel);
        var pausedDot = Assert.IsType<StageIndicator>(pausedStage.Template.FindName("Indicator", pausedStage));
        Assert.False(pausedDot.HasAnimatedProperties);
        double pausedPhase = pausedDot.WavePhase;
        PumpFor(TimeSpan.FromMilliseconds(150));
        Assert.Equal(pausedPhase, pausedDot.WavePhase);
        await engine.UpdateWatchAsync(engine.State.Watches[0].Key, "", true, TestContext.Current.CancellationToken);
        await model.ReloadSelectionsAsync(TestContext.Current.CancellationToken);
        Flush(live);
        model.SelectStageCommand.Execute(model.VisiblePipelines[0].Stages[0]);
        Flush(live);
        Capture(live, "live-backend");
        clock.Advance();
        provider.Runs[0] = provider.Runs[0] with { Stages = [stage with { CompletedJobs = 3 }] };
        await model.RefreshAsync(TestContext.Current.CancellationToken);
        Flush(live);
        Button halfStage = Descendants<Button>(list).Single(button => button.DataContext is StageViewModel);
        var halfProgress = Assert.IsType<StageIndicator>(halfStage.Template.FindName("Indicator", halfStage));
        Assert.Equal(0.5, halfProgress.Progress);
        Assert.True(halfProgress.HasAnimatedProperties);
        Assert.True(ReadPixel(halfProgress, 20, 11).B > incompleteRing.B + 50,
            "The right-hand arc must fill when progress advances from one sixth to one half.");
        Assert.True(ReadPixel(halfProgress, 20, 11).B > ReadPixel(halfProgress, 1, 11).B + 50,
            "Half progress must not color the left-hand arc.");
        byte[] firstWave = RenderPixels(halfProgress);
        PumpFor(TimeSpan.FromMilliseconds(350));
        Assert.False(firstWave.SequenceEqual(RenderPixels(halfProgress)), "The wave surface must visibly move.");
        Assert.Equal(1, halfProgress.Opacity);
        Assert.Empty(notifications.Sent);
        Capture(live, "half-progress");
        live.Hide();
        Flush(live);
        Assert.False(halfProgress.HasAnimatedProperties);
        live.Show();
        Flush(live);
        Assert.True(halfProgress.HasAnimatedProperties);

        var add = new AddDevOpsPipelineWindow(model, "");
        add.Owner = live;
        add.Show();
        var addModel = Assert.IsType<AddDevOpsPipelineViewModel>(add.DataContext);
        addModel.Query = "Commerce";
        await addModel.SearchAsync(false, TestContext.Current.CancellationToken);
        Flush(add);
        Assert.Single(addModel.Matches);
        Capture(add, "live-add-pipeline");
        add.Close();

        clock.Advance();
        provider.Runs[0] = provider.Runs[0] with
        {
            Status = PipelineStatus.Succeeded,
            FinishedAt = clock.Now,
            Stages = [stage with { Status = PipelineStatus.Succeeded, FinishedAt = clock.Now, CompletedJobs = 6 }],
        };
        await model.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Single(notifications.Sent);
        Assert.Equal(RunState.Succeeded, model.SelectedStage?.State);
        Assert.True(model.DetailsOpen);
        Flush(live);
        Button completedStage = Descendants<Button>(list).Single(button => button.DataContext is StageViewModel);
        var completedIndicator = Assert.IsType<StageIndicator>(completedStage.Template.FindName("Indicator", completedStage));
        Assert.False(completedIndicator.HasAnimatedProperties);
        AssertSolidSuccess(completedIndicator);
        clock.Advance();
        provider.Error = new ProviderException("Synthetic offline connection");
        await model.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.True(model.VisiblePipelines[0].IsStale);
        Assert.Equal(RunState.Succeeded, model.VisiblePipelines[0].State);
        Assert.Contains("offline", model.MonitorStatus);
        Flush(live);
        Capture(live, "live-offline");
        var management = new ManagePipelinesWindow(model) { Owner = live };
        management.Show();
        Flush(management);
        var manager = Assert.IsType<ManagePipelinesViewModel>(management.DataContext);
        Assert.Single(manager.Items);
        var enabled = Assert.IsType<CheckBox>(management.FindName("EnabledToggle"));
        Assert.IsAssignableFrom<IToggleProvider>(new CheckBoxAutomationPeer(enabled).GetPattern(PatternInterface.Toggle)).Toggle();
        var save = Assert.IsType<Button>(management.FindName("SaveButton"));
        Assert.True(save.TranslatePoint(new Point(0, save.ActualHeight), management).Y < management.ActualHeight - 40,
            "Management actions must be visible without scrolling.");
        Assert.IsAssignableFrom<IInvokeProvider>(new ButtonAutomationPeer(save).GetPattern(PatternInterface.Invoke)).Invoke();
        Flush(management);
        Assert.False(engine.State.Watches[0].Enabled);
        Assert.True(model.VisiblePipelines[0].IsPaused);
        Capture(management, "manage-pipelines");
        await manager.RemoveAsync(TestContext.Current.CancellationToken);
        Flush(management);
        Flush(live);
        Assert.Empty(model.VisiblePipelines);
        Assert.False(model.DetailsOpen);
        Assert.False(Assert.IsType<Button>(management.FindName("RemoveButton")).IsEnabled);
        management.Close();
        live.ExitApplication();
        Assert.False(live.IsVisible);
    }

    private static async Task VerifyGroupedRunsWindow(Window owner)
    {
        var clock = new TestClock();
        var stage = new StageSnapshot("build", "Build", 1, PipelineStatus.Running, clock.Now, null, null, "", [])
        {
            TotalJobs = 4,
            CompletedJobs = 2,
            TimelineRecordId = "stage-record",
        };
        var provider = new FakePipelineProvider
        {
            Runs =
            [
                FakePipelineProvider.Run(100, PipelineStatus.Succeeded) with { FinishedAt = clock.Now },
                FakePipelineProvider.Run(101) with { Stages = [stage] },
                FakePipelineProvider.Run(102, PipelineStatus.Succeeded, "refs/heads/release") with
                {
                    FinishedAt = clock.Now, Stages = [stage with { Status = PipelineStatus.Succeeded }],
                },
                FakePipelineProvider.Run(103, PipelineStatus.Failed) with { FinishedAt = clock.Now, QueuedAt = clock.Now.AddHours(-2) },
            ],
        };
        using var engine = new MonitorEngine(provider, new MemoryStateStore(), clock);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), TestContext.Current.CancellationToken);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline, 100), TestContext.Current.CancellationToken);
        var monitor = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        var browser = new RecordingBrowser();
        var window = new MainWindow(monitor, browser) { Owner = owner };
        window.Show();
        Flush(window);
        var list = Assert.IsType<ListBox>(window.FindName("PipelineList"));
        Assert.Equal(3, list.Items.Count);
        Assert.Single(Descendants<GroupItem>(list));
        Assert.Single(Descendants<Button>(list), button => button.DataContext is PipelineGroupViewModel);
        Button unpin = Assert.Single(Descendants<Button>(list), button => button.IsVisible && button.DataContext is PipelineViewModel);
        Assert.Equal(100, Assert.IsType<PipelineViewModel>(unpin.DataContext).RunId);
        ListBoxItem pinnedRow = Descendants<ListBoxItem>(list).Single(row => row.DataContext is PipelineViewModel { RunId: 100 });
        RaiseDoubleClick(pinnedRow, pinnedRow, MouseButton.Left);
        Assert.Equal(((PipelineViewModel)pinnedRow.DataContext).BrowserLink, Assert.Single(browser.Opened));
        Capture(window, "grouped-runs-dark");
        monitor.IsDarkTheme = false;
        Flush(window);
        Capture(window, "grouped-runs-light");

        ToggleButton toggle = Assert.Single(Descendants<ToggleButton>(list));
        Assert.IsAssignableFrom<IToggleProvider>(new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
        Flush(window);
        Assert.All(Descendants<ListBoxItem>(list), row => Assert.False(row.IsVisible));
        clock.Advance();
        await monitor.RefreshAsync(TestContext.Current.CancellationToken);
        Flush(window);
        Assert.False(monitor.VisiblePipelines[0].Group.IsExpanded);
        monitor.SearchText = "no match";
        monitor.SearchText = "";
        Flush(window);
        Assert.False(monitor.VisiblePipelines[0].Group.IsExpanded);
        toggle = Assert.Single(Descendants<ToggleButton>(list));
        Assert.IsAssignableFrom<IToggleProvider>(new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
        Flush(window);
        Assert.All(Descendants<ListBoxItem>(list), row => Assert.True(row.IsVisible));
        Assert.Single(Descendants<Button>(list), button => button.DataContext is StageViewModel { State: RunState.Running });

        await monitor.RemoveSelectionAsync(engine.State.Watches.Single(watch => watch.RunId is null).Key, TestContext.Current.CancellationToken);
        Flush(window);
        Assert.Equal(100, Assert.Single(monitor.VisiblePipelines).RunId);
        Assert.Equal("Pinned runs", monitor.VisiblePipelines[0].Group.ScopeLabel);
        Assert.DoesNotContain(Descendants<Button>(list), button => button.IsVisible && button.DataContext is PipelineGroupViewModel);
        window.ExitApplication();
    }

    private static async Task VerifyStartupTopmostAndStatusBar(MainWindow owner)
    {
        System.Drawing.Point originalCursor = System.Windows.Forms.Cursor.Position;
        try
        {
            foreach (bool taskbar in new[] { true, false })
            {
                MoveCursor(new Point(20, 20));
                var store = new MemoryStateStore
                {
                    State = new MonitorState { Preferences = new() { AlwaysOnTop = true, ShowInTaskbar = taskbar, OpacityPercent = 35 } },
                };
                var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run()] };
                using var engine = new MonitorEngine(provider, store, new TestClock());
                await engine.InitializeAsync(TestContext.Current.CancellationToken);
                await engine.AddAsync(new(FakePipelineProvider.Pipeline), TestContext.Current.CancellationToken);
                var model = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
                var browser = new RecordingBrowser();
                var window = new MainWindow(model, browser);
                window.Show();
                Flush(window);
                PumpFor(TimeSpan.FromMilliseconds(300));
                Assert.True(window.Topmost);
                Assert.Equal(taskbar, window.ShowInTaskbar);
                Assert.True((GetWindowLong(new WindowInteropHelper(window).Handle, -20) & 8) != 0,
                    $"Native topmost must match the saved setting (taskbar={taskbar}, active={window.IsActive}, interactive={model.IsInteractive}).");

                owner.ShowAndActivate();
                Flush(window);
                PumpFor(TimeSpan.FromMilliseconds(300));
                Assert.False(window.IsActive);
                model.UpdateWindowInteraction(false, false);
                model.UpdateWindowInteraction(false, true);
                PumpFor(TimeSpan.FromMilliseconds(600));
                Assert.Equal(0.35, window.Opacity, 3);

                var statusBar = Assert.IsType<Border>(window.FindName("StatusBar"));
                Assert.NotNull(statusBar.Background);
                MoveCursor(GetActivationButton(window).PointToScreen(new Point(30, 10)));
                PumpFor(TimeSpan.FromMilliseconds(600));
                Assert.Equal(1, window.Opacity, 3);
                Assert.False(window.IsActive);
                MoveCursor(window.PointToScreen(new Point(60, 120)));
                PumpFor(TimeSpan.FromMilliseconds(600));
                Assert.Equal(1, window.Opacity, 3);
                Assert.False(window.IsActive);
                var list = Assert.IsType<ListBox>(window.FindName("PipelineList"));
                var row = Assert.Single(Descendants<ListBoxItem>(list));
                RaiseDoubleClick(row, row, MouseButton.Left);
                Assert.Equal(model.VisiblePipelines[0].BrowserLink, Assert.Single(browser.Opened));
                var floating = GetActivationWindow(window);
                double originalLeft = floating.Left;
                double monitorLeft = window.Left;
                Point dragStart = GetActivationButton(window).PointToScreen(new Point(30, 10));
                MoveCursor(dragStart);
                PumpFor(TimeSpan.FromMilliseconds(80));
                Task drag = Task.Run(() =>
                {
                    Thread.Sleep(150);
                    MoveCursor(new Point(dragStart.X + 40, dragStart.Y + 20));
                    Thread.Sleep(150);
                    MouseEvent(0x04, 0, 0, 0, UIntPtr.Zero);
                });
                MouseEvent(0x02, 0, 0, 0, UIntPtr.Zero);
                PumpFor(TimeSpan.FromMilliseconds(500));
                await drag;
                await floating.PendingSave;
                Assert.NotEqual(originalLeft, floating.Left);
                Assert.Equal(monitorLeft, window.Left);
                Assert.Equal(floating.Left, store.State.Preferences.HoverButtonLeft);
                Assert.Equal(floating.Top, store.State.Preferences.HoverButtonTop);
                Assert.False(window.IsActive, "Dragging the floating button must not take focus.");
                MoveCursor(new Point(20, 20));
                window.Hide();
                PumpFor(TimeSpan.FromMilliseconds(600));
                Assert.Equal(0.35, model.TargetOpacity);
                window.ShowAndActivate();
                Flush(window);
                PumpFor(TimeSpan.FromMilliseconds(600));
                Assert.Equal(1, window.Opacity, 3);
                Assert.NotEqual(0, GetWindowLong(new WindowInteropHelper(window).Handle, -20) & 8);

                var toggle = Assert.IsType<ToggleButton>(window.FindName("TopmostToggle"));
                Assert.IsAssignableFrom<IToggleProvider>(new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
                toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Flush(window);
                Assert.False(store.State.Preferences.AlwaysOnTop);
                Assert.Equal(0, GetWindowLong(new WindowInteropHelper(window).Handle, -20) & 8);
                window.ExitApplication();
            }
        }
        finally
        {
            System.Windows.Forms.Cursor.Position = originalCursor;
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr window, int index);

    private static async Task VerifyMousePassthrough()
    {
        System.Drawing.Point originalCursor = System.Windows.Forms.Cursor.Position;
        var text = new TextBox
        {
            Text = "Select this text through the passive pipeline monitor.",
            Style = null,
            Padding = new Thickness(0),
            Margin = new Thickness(40, 100, 40, 0),
            Height = 36,
            VerticalAlignment = VerticalAlignment.Top,
        };
        var underlying = new Window
        {
            Title = "Pipeline Monitor input test",
            Left = 100,
            Top = 100,
            Width = 780,
            Height = 540,
            WindowStyle = WindowStyle.None,
            Content = text,
        };
        var provider = new FakePipelineProvider { Runs = [FakePipelineProvider.Run()] };
        var store = new MemoryStateStore
        {
            State = new MonitorState { Preferences = new() { AlwaysOnTop = true, OpacityPercent = 35 } },
        };
        using var engine = new MonitorEngine(provider, store, new TestClock());
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.AddAsync(new(FakePipelineProvider.Pipeline), TestContext.Current.CancellationToken);
        var model = new MonitorViewModel(new RecordingWindowsNotifications(), engine, provider);
        var browser = new RecordingBrowser();
        var overlay = new MainWindow(model, browser) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 100, Top = 100 };
        provider.Runs[0] = provider.Runs[0] with
        {
            Stages =
            [
                new StageSnapshot("build", "Build", 1, PipelineStatus.Succeeded, null, null, null, "", []),
                new StageSnapshot("deploy", "Deploy", 1, PipelineStatus.Running, null, null, null, "", [])
                {
                    CompletedJobs = 1, TotalJobs = 3,
                },
            ],
        };
        int presses = 0;
        text.PreviewMouseLeftButtonDown += (_, _) => presses++;
        try
        {
            MouseEvent(0x04, 0, 0, 0, UIntPtr.Zero);
            MoveCursor(new Point(20, 20));
            underlying.Show();
            overlay.Show();
            Flush(overlay);
            model.IsDarkTheme = false;
            model.IsDarkTheme = true;
            Flush(overlay);
            underlying.Activate();
            PumpFor(TimeSpan.FromMilliseconds(100));
            MoveCursor(text.PointToScreen(new Point(5, 15)));
            PumpFor(TimeSpan.FromMilliseconds(700));
            Assert.False(overlay.IsActive);
            Assert.NotEqual(0, GetWindowLong(new WindowInteropHelper(overlay).Handle, -20) & 0x20);
            MouseEvent(0x02, 0, 0, 0, UIntPtr.Zero);
            PumpFor(TimeSpan.FromMilliseconds(80));
            Assert.Equal(1, presses);
            Assert.True(text.IsMouseCaptured, "The underlying text box must capture the drag.");
            MoveCursor(text.PointToScreen(new Point(160, 15)));
            PumpFor(TimeSpan.FromMilliseconds(80));
            MouseEvent(0x04, 0, 0, 0, UIntPtr.Zero);
            PumpFor(TimeSpan.FromMilliseconds(100));
            Assert.True(text.IsKeyboardFocusWithin);
            Assert.True(text.SelectionLength > 0, $"Dragging through the monitor must select text in the underlying window. Caret: {text.CaretIndex}; pointer: {Mouse.GetPosition(text)}; captured: {text.IsMouseCaptured}.");
            Assert.False(overlay.IsActive);
            Assert.Equal(0.35, overlay.Opacity, 3);
            Assert.True(model.IsPassiveOverlay);
            VerifyPassiveOverlay(overlay);
            Capture(overlay, "passive-overlay-dark");
            model.IsDarkTheme = false;
            Flush(overlay);
            VerifyPassiveOverlay(overlay);
            Capture(overlay, "passive-overlay-light");
            model.IsDarkTheme = true;
            Flush(overlay);
            Point rowPosition = Assert.Single(Descendants<ListBoxItem>(overlay)).PointToScreen(new Point());

            var activationHint = GetActivationButton(overlay);
            Point activationPoint = activationHint.PointToScreen(new Point(30, 10));
            text.Select(0, 0);
            MoveCursor(text.PointToScreen(new Point(5, 15)));
            MouseEvent(0x02, 0, 0, 0, UIntPtr.Zero);
            PumpFor(TimeSpan.FromMilliseconds(60));
            MoveCursor(Assert.IsType<Border>(overlay.FindName("StatusBar")).PointToScreen(new Point(30, 10)));
            PumpFor(TimeSpan.FromMilliseconds(150));
            Assert.False(model.IsInteractive, "The old statusbar must not activate the monitor.");
            MouseEvent(0x04, 0, 0, 0, UIntPtr.Zero);
            MoveCursor(activationPoint);
            PumpFor(TimeSpan.FromMilliseconds(700));
            Assert.Equal(1, overlay.Opacity, 3);
            Assert.False(overlay.IsActive);
            Assert.False(model.IsPassiveOverlay);
            Assert.True(activationHint.IsVisible, "The detached button remains available for dragging while interacting.");
            Assert.Equal(1, Assert.IsType<Border>(overlay.FindName("TitleBar")).Opacity);
            Assert.Equal(1, Assert.IsType<DockPanel>(overlay.FindName("StatusBarContents")).Opacity);
            Assert.Equal(255, ReadPixel(overlay, 5, 20).A);
            Assert.Equal(0, GetWindowLong(new WindowInteropHelper(overlay).Handle, -20) & 0x20);
            var row = Assert.Single(Descendants<ListBoxItem>(Assert.IsType<ListBox>(overlay.FindName("PipelineList"))));
            Assert.Equal(rowPosition, row.PointToScreen(new Point()));
            MoveCursor(row.PointToScreen(new Point(40, 10)));
            PumpFor(TimeSpan.FromMilliseconds(100));
            Assert.False(overlay.IsActive);
            for (int click = 0; click < 2; click++)
            {
                MouseEvent(0x02, 0, 0, 0, UIntPtr.Zero);
                MouseEvent(0x04, 0, 0, 0, UIntPtr.Zero);
                PumpFor(TimeSpan.FromMilliseconds(60));
            }
            Assert.Equal(model.VisiblePipelines[0].BrowserLink, Assert.Single(browser.Opened));
            MoveCursor(new Point(20, 20));
            underlying.Activate();
            PumpFor(TimeSpan.FromMilliseconds(2700));
            Assert.NotEqual(0, GetWindowLong(new WindowInteropHelper(overlay).Handle, -20) & 0x20);
            model.ShowHoverButton = false;
            Flush(overlay);
            Assert.False(activationHint.IsVisible);
            overlay.ShowAndActivate();
            Flush(overlay);
            Assert.True(model.IsInteractive);
            overlay.WindowState = WindowState.Minimized;
            model.ShowHoverButton = true;
            Flush(overlay);
            Assert.False(activationHint.IsVisible);
        }
        finally
        {
            MouseEvent(0x04, 0, 0, 0, UIntPtr.Zero);
            overlay.ExitApplication();
            underlying.Close();
            System.Windows.Forms.Cursor.Position = originalCursor;
        }
    }

    private static void MoveCursor(Point position) =>
        System.Windows.Forms.Cursor.Position = new System.Drawing.Point((int)position.X, (int)position.Y);

    private static void VerifyPassiveOverlay(MainWindow window)
    {
        Assert.Equal(0, Assert.IsType<Border>(window.FindName("TitleBar")).Opacity);
        Assert.True(Assert.IsType<Border>(window.FindName("TitleBar")).IsAncestorOf(Assert.IsType<Grid>(window.FindName("SearchToolbar"))));
        Assert.Equal(0, Assert.IsType<DockPanel>(window.FindName("SummaryBar")).Opacity);
        Assert.Equal(0, Assert.IsType<DockPanel>(window.FindName("StatusBarContents")).Opacity);
        foreach ((int x, int y) in new[] { (5, 20), (40, 60), (5, 100), (400, 400), (40, 525), (0, 0) })
        {
            Assert.Equal(0, ReadPixel(window, x, y).A);
        }
        var row = Assert.Single(Descendants<ListBoxItem>(window));
        var card = Assert.IsType<Border>(row.Template.FindName("Card", row));
        Assert.True(row.IsSelected);
        Assert.Equal(Assert.IsType<SolidColorBrush>(window.FindResource("SelectionBrush")).Color, Assert.IsType<SolidColorBrush>(card.Background).Color);
        Assert.Equal(Assert.IsType<SolidColorBrush>(window.FindResource("AccentBrush")).Color, Assert.IsType<SolidColorBrush>(card.BorderBrush).Color);
        var hint = GetActivationButton(window);
        Assert.True(hint.IsVisible);
        Assert.NotSame(window, Window.GetWindow(hint));
        Assert.Contains(RenderPixels(row).Where((_, index) => index % 4 == 3), alpha => alpha > 0);
        Button completedStage = Assert.Single(Descendants<Button>(row), button => button.DataContext is StageViewModel { State: RunState.Succeeded });
        Point dotCenter = completedStage.TranslatePoint(new Point(11, 11), window);
        Assert.InRange(ReadPixel(window, (int)dotCenter.X, (int)dotCenter.Y).A, (byte)80, (byte)100);
        Assert.All(Descendants<Button>(row).Where(button => button.DataContext is PipelineViewModel), button => Assert.Equal(0, button.Opacity));
        Assert.True(Assert.IsType<Border>(window.FindName("StatusBar")).ActualHeight > 20);
    }

    [DllImport("user32.dll", EntryPoint = "mouse_event")]
    private static extern void MouseEvent(uint flags, uint x, uint y, uint data, UIntPtr extraInfo);

    private static OverlayActivationWindow GetActivationWindow(MainWindow owner) =>
        Assert.Single(Application.Current.Windows.OfType<OverlayActivationWindow>(), window => window.Owner == owner);

    private static Border GetActivationButton(MainWindow owner) =>
        Assert.IsType<Border>(GetActivationWindow(owner).FindName("ActivationButton"));

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    private static void RaiseDoubleClick(Control control, object source, MouseButton button)
    {
        control.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button)
        {
            RoutedEvent = Control.MouseDoubleClickEvent,
            Source = source,
        });
    }

    private static void VerifyStageIndicators(MainWindow window)
    {
        Button[] buttons = Descendants<Button>(window).Where(button => button.DataContext is StageViewModel).ToArray();
        foreach (Button button in buttons)
        {
            Assert.Null(button.Content);
            var stage = Assert.IsType<StageViewModel>(button.DataContext);
            string resource = stage.State switch
            {
                RunState.Running => "BlueBrush",
                RunState.Succeeded => "AccentBrush",
                RunState.Failed => "RedBrush",
                RunState.WaitingForApproval or RunState.SucceededWithIssues => "AmberBrush",
                _ => "MutedBrush",
            };
            var dot = Assert.IsType<StageIndicator>(button.Template.FindName("Indicator", button));
            Assert.Equal(Assert.IsType<SolidColorBrush>(window.FindResource(resource)).Color, Assert.IsType<SolidColorBrush>(dot.Foreground).Color);
            Assert.Equal(stage.State is RunState.Running or RunState.WaitingForApproval, dot.HasAnimatedProperties);
            if (stage.State == RunState.Succeeded)
            {
                AssertSolidSuccess(dot);
            }
            if (stage.State == RunState.Cancelled)
            {
                Color grey = Assert.IsType<SolidColorBrush>(window.FindResource("MutedBrush")).Color;
                foreach ((int x, int y) in new[] { (11, 11), (4, 11), (18, 11), (11, 4), (11, 18), (5, 5) })
                {
                    Assert.Equal(grey, ReadPixel(dot, x, y));
                }
            }
        }
        Button running = buttons.First(button => ((StageViewModel)button.DataContext).State == RunState.Running);
        var animated = Assert.IsType<StageIndicator>(running.Template.FindName("Indicator", running));
        Assert.Equal(0, animated.Progress);
        byte[] initialWave = RenderPixels(animated);
        var samples = new List<double>();
        for (int index = 0; index < 12; index++)
        {
            PumpFor(TimeSpan.FromMilliseconds(90));
            samples.Add(animated.WavePhase);
            Assert.Equal(1, animated.Opacity);
        }
        Assert.True(samples.Max() - samples.Min() > 1, "An active stage must advance the wave, without blinking.");
        Assert.False(initialWave.SequenceEqual(RenderPixels(animated)), "The wave must remain visible before any job completes.");
        var model = Assert.IsType<MonitorViewModel>(window.DataContext);
        ((StageViewModel)running.DataContext).CompleteDemo();
        Flush(window);
        Assert.False(animated.HasAnimatedProperties);
        AssertSolidSuccess(animated);
        model.ResetDemoCommand.Execute(null);
        Flush(window);
    }

    private static void AssertSolidSuccess(StageIndicator indicator)
    {
        Color green = Assert.IsType<SolidColorBrush>(indicator.Foreground).Color;
        foreach ((int x, int y) in new[] { (11, 11), (4, 11), (18, 11), (11, 4), (11, 18), (5, 5) })
        {
            Assert.Equal(green, ReadPixel(indicator, x, y));
        }
    }

    private static Color ReadPixel(FrameworkElement element, int x, int y)
    {
        byte[] pixels = RenderPixels(element);
        int index = (y * (int)element.ActualWidth + x) * 4;
        return Color.FromArgb(pixels[index + 3], pixels[index + 2], pixels[index + 1], pixels[index]);
    }

    private static byte[] RenderPixels(FrameworkElement element)
    {
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }

    private sealed class RecordingBrowser : IBrowserService
    {
        public List<Uri> Opened { get; } = [];
        public Exception? Error { get; set; }
        public void Open(Uri uri)
        {
            if (Error is not null)
            {
                throw Error;
            }
            Opened.Add(uri);
        }
    }

    private static void Flush(Window window)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static void PumpFor(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void VerifyHiddenWindowNotification(MainWindow window)
    {
        window.Hide();
        Flush(window);
        Assert.False(window.IsVisible);
        var notifications = new WindowsNotificationService();
        var tags = new List<string>();
        try
        {
            foreach (string title in new[] { "Run succeeded", "Run failed" })
            {
                string tag = notifications.Show(title, "Synthetic test run. The monitor is hidden; this is not a real pipeline event.");
                tags.Add(tag);
                Assert.True(SpinWait.SpinUntil(
                    () => ToastNotificationManagerCompat.History.GetHistory().Any(toast => toast.Tag == tag),
                    TimeSpan.FromSeconds(8)), "The toast must appear in Windows notification history while the window is hidden.");
                var toast = ToastNotificationManagerCompat.History.GetHistory().Single(item => item.Tag == tag);
                var xml = XDocument.Parse(toast.Content.GetXml());
                Assert.Contains(xml.Descendants("text"), text => text.Value == title);
                var logo = xml.Descendants("image").Single(image => (string?)image.Attribute("placement") == "appLogoOverride");
                Assert.True(File.Exists(new Uri(logo.Attribute("src")!.Value).LocalPath));
                var action = xml.Descendants("action").Single();
                Assert.Equal("Open monitor", (string?)action.Attribute("content"));
                Assert.Equal("action=show-monitor", (string?)action.Attribute("arguments"));
            }
        }
        finally
        {
            foreach (string tag in tags)
            {
                ToastNotificationManagerCompat.History.Remove(tag, WindowsNotificationService.NotificationGroup);
            }
            window.ShowAndActivate();
        }
    }

    private static void Capture(Window window, string name)
    {
        string? directory = Environment.GetEnvironmentVariable("PIPELINEMONITOR_PREVIEW_DIRECTORY");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream output = File.Create(Path.Combine(directory, $"{name}.png"));
        encoder.Save(output);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T item)
            {
                yield return item;
            }

            foreach (T descendant in Descendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private sealed class BindingErrorListener : TraceListener
    {
        public List<string> Errors { get; } = [];
        public override void Write(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Errors.Add(message);
            }
        }

        public override void WriteLine(string? message) => Write(message);
    }
}
