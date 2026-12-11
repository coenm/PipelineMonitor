namespace PipelineMonitor.Desktop;

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

internal sealed class WindowMousePassthrough(Window window, FrameworkElement activationArea, Func<bool> canReveal, Action reveal, Action<string> reportError) : IDisposable
{
    private const int ExtendedStyle = -20;
    private const int Transparent = 0x20;
    private const int Topmost = 0x8;
    private const uint NoMoveSizeOrActivate = 0x13;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private bool _started;
    private bool _cursorUnavailable;
    private bool _disposed;

    public void Update(bool interactive)
    {
        if (_disposed)
        {
            return;
        }
        if (!_started)
        {
            _timer.Tick += OnTick;
            _started = true;
        }
        _timer.Stop();
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }
        try
        {
            int style = GetWindowLong(handle, ExtendedStyle);
            if (style == 0 && Marshal.GetLastPInvokeError() != 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            // WPF can recreate the taskbar window after Topmost was applied.
            if (window.IsVisible && ((style & Topmost) != 0) != window.Topmost)
            {
                if (!SetWindowPos(handle, new IntPtr(window.Topmost ? -1 : -2), 0, 0, 0, 0, NoMoveSizeOrActivate))
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
                style = GetWindowLong(handle, ExtendedStyle);
                if (style == 0 && Marshal.GetLastPInvokeError() != 0)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
            }
            int next = interactive ? style & ~Transparent : style | Transparent;
            if (style != next && SetWindowLong(handle, ExtendedStyle, next) == 0 && Marshal.GetLastPInvokeError() != 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            if (!interactive && window.IsVisible && window.WindowState != WindowState.Minimized)
            {
                _timer.Start();
            }
        }
        catch (Win32Exception exception)
        {
            reportError($"Mouse passthrough could not be updated: {exception.Message}");
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        // A transparent layered window receives no mouse events, so poll the floating activation button.
        if (!canReveal() || !activationArea.IsVisible)
        {
            return;
        }
        if (!TryGetCursor(out NativePoint cursor))
        {
            return;
        }
        if (GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 || GetAsyncKeyState(4) < 0)
        {
            return;
        }
        Point position = activationArea.PointFromScreen(new Point(cursor.X, cursor.Y));
        if (new Rect(activationArea.RenderSize).Contains(position))
        {
            reveal();
        }
    }

    private bool TryGetCursor(out NativePoint cursor)
    {
        if (!GetCursorPos(out cursor))
        {
            if (!_cursorUnavailable)
            {
                Trace.TraceWarning("Mouse passthrough: cursor position is unavailable on the current input desktop.");
                _cursorUnavailable = true;
            }
            return false; // The input desktop may temporarily be unavailable (for example, while locked).
        }
        _cursorUnavailable = false;
        return true;
    }

    internal bool IsPointerOver(FrameworkElement element)
    {
        if (!TryGetCursor(out NativePoint cursor))
        {
            return false;
        }
        Point point = element.PointFromScreen(new Point(cursor.X, cursor.Y));
        return new Rect(element.RenderSize).Contains(point);
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr window, int index, int value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
