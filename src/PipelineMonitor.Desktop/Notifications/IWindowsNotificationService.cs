namespace PipelineMonitor.Desktop.Notifications;

using System;

public interface IWindowsNotificationService
{
    event Action<string>? DeliveryFailed;
    string Show(string title, string message);
}
