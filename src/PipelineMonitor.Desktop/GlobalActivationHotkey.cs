namespace PipelineMonitor.Desktop;

using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

internal sealed class GlobalActivationHotkey : IDisposable
{
    private const int Id = 0x504D;
    private readonly HwndSource _source;
    private readonly Action _activate;
    private readonly Action<string> _reportError;
    private readonly bool _registered;

    public GlobalActivationHotkey(Window window, Action activate, Action<string> reportError)
    {
        _activate = activate;
        _reportError = reportError;
        _source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
        _registered = RegisterHotKey(_source.Handle, Id, 0x4003, 0x50); // Ctrl+Alt+P, no repeat
        if (!_registered)
        {
            reportError($"Ctrl+Alt+P could not be registered: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
            return;
        }
        _source.AddHook(OnMessage);
    }

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x312 && wParam.ToInt32() == Id)
        {
            handled = true;
            _activate();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_registered)
        {
            if (!UnregisterHotKey(_source.Handle, Id))
            {
                _reportError($"Ctrl+Alt+P could not be unregistered: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
            }
            _source.RemoveHook(OnMessage);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
