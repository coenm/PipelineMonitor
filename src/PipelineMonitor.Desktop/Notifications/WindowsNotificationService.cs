namespace PipelineMonitor.Desktop.Notifications;

using System;
using System.IO;
using System.Windows;
using Microsoft.Toolkit.Uwp.Notifications;
using Windows.UI.Notifications;

public sealed class WindowsNotificationService : IWindowsNotificationService
{
    public const string NotificationGroup = "PipelineMonitor";
    public event Action<string>? DeliveryFailed;

    public string Show(string title, string message)
    {
        ToastNotifierCompat notifier = ToastNotificationManagerCompat.CreateToastNotifier();
        if (notifier.Setting != NotificationSetting.Enabled)
        {
            throw new InvalidOperationException($"Windows notifications are disabled ({notifier.Setting}). Enable them in Windows Settings > System > Notifications.");
        }

        string tag = Guid.NewGuid().ToString("N")[..16];
        var content = new ToastContentBuilder()
            .AddArgument("action", "show-monitor")
            .AddAppLogoOverride(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "PipelineMonitor.png")))
            .AddText(title)
            .AddText(message)
            .AddAttributionText("Pipeline Monitor")
            .AddButton(new ToastButton().SetContent("Open monitor").AddArgument("action", "show-monitor"))
            .GetToastContent();
        content.Audio = new ToastAudio { Silent = true };
        var notification = new ToastNotification(content.GetXml())
        {
            Tag = tag,
            Group = NotificationGroup,
        };
        notification.Failed += (_, args) =>
        {
            string error = $"Windows could not display the notification: {args.ErrorCode.Message}";
            Application.Current.Dispatcher.BeginInvoke(new Action(() => DeliveryFailed?.Invoke(error)));
        };
        notifier.Show(notification);
        return tag;
    }
}
