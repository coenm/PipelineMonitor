namespace PipelineMonitor.Desktop;

using System;
using System.Runtime.InteropServices;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using Microsoft.Toolkit.Uwp.Notifications;
using PipelineMonitor.Desktop.Notifications;
using PipelineMonitor.Desktop.ViewModels;
using PipelineMonitor.Desktop.Storage;
using PipelineMonitor.Core;
using PipelineMonitor.AzureDevOps;
using SimpleInjector;

public partial class App : Application
{
    private readonly Container _container = new();
    public bool DemoMode { get; init; }
    private Mutex? _instanceMutex;
    private bool _ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _container.RegisterSingleton<IWindowsNotificationService, WindowsNotificationService>();
        bool demo = DemoMode || e.Args.Contains("--demo", StringComparer.OrdinalIgnoreCase);
        if (!demo)
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            _instanceMutex = new Mutex(true, $"Local\\PipelineMonitor.{identity.User?.Value}", out _ownsMutex);
            if (!_ownsMutex)
            {
                MessageBox.Show("Pipeline Monitor is already running. Open it using its system tray icon.", "Pipeline Monitor");
                Shutdown();
                return;
            }
        }
        _container.RegisterInstance(TimeProvider.System);
        _container.RegisterSingleton(() => new PrivateFileStore(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PipelineMonitor")));
        _container.RegisterSingleton<ICredentialStore, DpapiCredentialStore>();
        _container.RegisterSingleton<IMonitorStateStore, JsonMonitorStateStore>();
        _container.RegisterSingleton(() => new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, Credentials = null, UseCookies = false,
        })
        {
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 16 * 1024 * 1024,
        });
        _container.RegisterSingleton<IPipelineProvider, AzureDevOpsProvider>();
        _container.RegisterSingleton<MonitorEngine>();
        _container.RegisterSingleton(() => new MonitorViewModel(_container.GetInstance<IWindowsNotificationService>(),
            demo ? null : _container.GetInstance<MonitorEngine>(),
            demo ? null : _container.GetInstance<IPipelineProvider>(),
            demo ? null : _container.GetInstance<ICredentialStore>()));
        _container.RegisterSingleton<MainWindow>();
        _container.RegisterSingleton<IBrowserService, BrowserService>();
        _container.RegisterSingleton<TrayIconService>();
        _container.Verify();
        MainWindow = _container.GetInstance<MainWindow>();
        MainWindow.Show();
        _container.GetInstance<TrayIconService>();
        try
        {
            ToastNotificationManagerCompat.OnActivated += OnNotificationActivated;
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            _container.GetInstance<MonitorViewModel>().ReportNotificationFailure(exception.Message);
        }
    }

    private void OnNotificationActivated(ToastNotificationActivatedEventArgsCompat args)
    {
        Dispatcher.BeginInvoke(new Action(() => _container.GetInstance<MainWindow>().ShowAndActivate()));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ToastNotificationManagerCompat.OnActivated -= OnNotificationActivated;
        _container.Dispose();
        if (_ownsMutex)
        {
            _instanceMutex?.ReleaseMutex();
        }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
