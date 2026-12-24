using Almanac.Core;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Almanac.App;

/// <summary>Hands upcoming alerts to Windows, which shows them even when Almanac is closed.</summary>
internal static class AlertScheduler
{
    private const string Group = "almanac";

    private static ToastNotifier Notifier()
    {
        // An app without a package needs this per-user entry before Windows will show its notifications.
        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppPaths.NotificationId))
            key.SetValue("DisplayName", "Almanac");
        return ToastNotificationManager.CreateToastNotifier(AppPaths.NotificationId);
    }

    /// <summary>Makes the Windows schedule match the plan. Returns a message when Windows is blocking alerts.</summary>
    internal static string? Sync(IReadOnlyList<PlannedAlert> plan)
    {
        var notifier = Notifier();
        if (plan.Count > 0) Introduce(notifier);
        var wanted = plan.ToDictionary(a => a.Key, StringComparer.Ordinal);
        foreach (var scheduled in notifier.GetScheduledToastNotifications())
            if (!wanted.Remove(scheduled.Tag)) notifier.RemoveFromSchedule(scheduled);
        foreach (var alert in wanted.Values)
        {
            if (alert.At <= DateTimeOffset.Now.AddSeconds(1)) continue;
            notifier.AddToSchedule(new ScheduledToastNotification(Content(alert), alert.At) { Tag = alert.Key, Group = Group });
        }
        return plan.Count == 0 || notifier.Setting == NotificationSetting.Enabled ? null
            : "Windows notifications are off, so Almanac alerts won't appear. Turn them on in Windows Settings > System > Notifications.";
    }

    /// <summary>
    /// Windows silently drops scheduled notifications from an app it has never shown one for, and reading
    /// Setting fails until then. One notification without a popup, removed at once, makes Almanac known.
    /// </summary>
    private static void Introduce(ToastNotifier notifier)
    {
        const int notFound = unchecked((int)0x80070490);
        try { _ = notifier.Setting; return; }
        catch (Exception e) when (e.HResult == notFound) { }
        var hello = new ToastNotification(Content(new("", DateTimeOffset.Now, "Almanac", "Alerts are ready.")))
        { SuppressPopup = true, ExpirationTime = DateTimeOffset.Now.AddSeconds(20) };
        notifier.Show(hello);
        for (var i = 0; i < 20; i++)
        {
            Thread.Sleep(50);
            try { _ = notifier.Setting; break; }
            catch (Exception e) when (e.HResult == notFound) { }
        }
        ToastNotificationManager.History.Clear(AppPaths.NotificationId);
    }

    /// <summary>Used by the uninstaller, so a removed app leaves no alerts behind.</summary>
    internal static void Clear()
    {
        var notifier = Notifier();
        foreach (var scheduled in notifier.GetScheduledToastNotifications()) notifier.RemoveFromSchedule(scheduled);
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\AppUserModelId\" + AppPaths.NotificationId, throwOnMissingSubKey: false);
    }

    private static XmlDocument Content(PlannedAlert alert)
    {
        var xml = new XmlDocument();
        xml.LoadXml("<toast duration=\"long\"><visual><binding template=\"ToastGeneric\"><text/><text/></binding></visual></toast>");
        var lines = xml.GetElementsByTagName("text");
        // CreateTextNode escapes event text; it is never parsed as markup.
        lines[0].AppendChild(xml.CreateTextNode(alert.Title));
        lines[1].AppendChild(xml.CreateTextNode(alert.Detail));
        return xml;
    }
}
