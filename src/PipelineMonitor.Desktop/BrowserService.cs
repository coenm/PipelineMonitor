namespace PipelineMonitor.Desktop;

using System;
using System.Diagnostics;

public interface IBrowserService
{
    void Open(Uri uri);
}

public sealed class BrowserService : IBrowserService
{
    public void Open(Uri uri) => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
}
