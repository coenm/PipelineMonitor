namespace PipelineMonitor.Desktop.Tests;

using System;
using System.Collections.Generic;
using PipelineMonitor.Desktop.Notifications;

internal sealed class RecordingWindowsNotifications : IWindowsNotificationService
{
    public event Action<string>? DeliveryFailed;
    public List<(string Title, string Message)> Sent { get; } = [];
    public Exception? SendError { get; set; }

    public string Show(string title, string message)
    {
        if (SendError is not null)
        {
            throw SendError;
        }

        Sent.Add((title, message));
        return "test-notification";
    }

    public void Fail(string message) => DeliveryFailed?.Invoke(message);
}
