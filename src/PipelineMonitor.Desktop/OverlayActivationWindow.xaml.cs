namespace PipelineMonitor.Desktop;

using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using PipelineMonitor.Desktop.ViewModels;

public partial class OverlayActivationWindow : Window
{
    private readonly MonitorViewModel _viewModel;
    private Task _saveTask = Task.CompletedTask;

    public OverlayActivationWindow(MonitorViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            // Keep dragging or hovering this tool window from taking focus from the user's work.
            var source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook((IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (message == 0x21) // WM_MOUSEACTIVATE
                {
                    handled = true;
                    return new IntPtr(3); // MA_NOACTIVATE
                }
                return IntPtr.Zero;
            });
        };
    }

    public Task PendingSave => _saveTask;
    public bool IsDragging { get; private set; }

    public void Place(MainWindow monitor)
    {
        double left = _viewModel.HoverButtonLeft ?? monitor.Left + (monitor.ActualWidth - ActualWidth) / 2;
        double top = _viewModel.HoverButtonTop ?? monitor.Top + monitor.ActualHeight + 4;
        // Saved coordinates are WPF DIPs; use this window's DPI to select the physical monitor.
        var transform = PresentationSource.FromVisual(this).CompositionTarget.TransformToDevice;
        Point physical = transform.Transform(new Point(left, top));
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)physical.X, (int)physical.Y));
        var inverse = transform;
        inverse.Invert();
        Point start = inverse.Transform(new Point(screen.WorkingArea.Left, screen.WorkingArea.Top));
        Point end = inverse.Transform(new Point(screen.WorkingArea.Right, screen.WorkingArea.Bottom));
        Left = Math.Clamp(left, start.X, Math.Max(start.X, end.X - ActualWidth));
        Top = Math.Clamp(top, start.Y, Math.Max(start.Y, end.Y - ActualHeight));
    }

    private async void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsDragging)
        {
            return;
        }
        e.Handled = true;
        IsDragging = true;
        try
        {
            DragMove();
            _saveTask = SavePositionAsync();
            await _saveTask;
        }
        finally
        {
            IsDragging = false;
        }
    }

    private async Task SavePositionAsync()
    {
        try
        {
            await _viewModel.SaveHoverButtonPositionAsync(Left, Top, CancellationToken.None);
        }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            _viewModel.ReportBackendError($"Hover button position could not be saved: {exception.Message}");
        }
    }
}
