using Microsoft.Toolkit.Uwp.Notifications;
using Remembar.Platform;
using Remembar.Reminders;

namespace Remembar.App.Notifications;

/// <summary>
/// Real Windows Action Center toasts via the UWP notifications compat shim (the perch/hypertree approach).
/// Works for an unpackaged Win32 app because <see cref="ToastNotificationManagerCompat"/> registers an
/// AppUserModelId and a COM activator on first use, so a click (or a button) reaches the running tray.
/// </summary>
/// <remarks>
/// Not a tray balloon: Windows 11 accepts balloons and then renders nothing (measured by hypertree; see its
/// docs/design/update-notifications.md). A reminder toast is tagged with the item id in the
/// <see cref="ReminderGroup"/>, so a second reminder for the same item replaces the first, and completing the
/// item elsewhere can withdraw it.
/// </remarks>
internal sealed class WindowsToastNotifier : INotifier
{
    private const string ReminderGroup = "reminders";
    private const string InfoGroup = "info";
    private const string SnoozeInput = "snoozeFor";

    public event Action<NotificationActivation>? Activated;

    public WindowsToastNotifier()
    {
        // Subscribing is what stands the COM activator up. The callback arrives on a background thread.
        ToastNotificationManagerCompat.OnActivated += OnToastActivated;
        NameTheSender();
    }

    public void ShowReminder(ReminderNotice notice)
    {
        try
        {
            var toast = new ToastContentBuilder()
                .AddArgument("action", NotificationActions.Open)
                .AddArgument("id", notice.TodoId)
                .AddText(notice.Title)
                .AddText(notice.Body);

            if (notice.FlagId is { } flagId)
            {
                toast.AddButton(new ToastButton().SetContent("Revisit later")
                        .AddArgument("action", NotificationActions.RevisitLater).AddArgument("id", notice.TodoId).AddArgument("flag", flagId))
                    .AddButton(new ToastButton().SetContent("Clear flag")
                        .AddArgument("action", NotificationActions.ClearFlag).AddArgument("id", notice.TodoId).AddArgument("flag", flagId));
            }
            else
            {
                var snooze = new ToastSelectionBox(SnoozeInput) { DefaultSelectionBoxItemId = SnoozeChoices.All[0].Id };
                foreach ((string id, string label) in SnoozeChoices.All)
                    snooze.Items.Add(new ToastSelectionBoxItem(id, label));
                toast.AddToastInput(snooze)
                    .AddButton(new ToastButton().SetContent("Done")
                        .AddArgument("action", NotificationActions.Complete).AddArgument("id", notice.TodoId))
                    .AddButton(new ToastButton().SetContent("Snooze")
                        .AddArgument("action", NotificationActions.Snooze).AddArgument("id", notice.TodoId));
            }

            // Stays in view until acted on (like a calendar reminder) rather than sliding away after 5s. A revisit gets its
            // own tag, so it sits beside the task's due reminder (and other flags') rather than replacing it.
            toast.SetToastScenario(ToastScenario.Reminder)
                 .Show(t => { t.Tag = notice.FlagId is { } f ? FlagTag(notice.TodoId, f) : notice.TodoId; t.Group = ReminderGroup; });
        }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "WindowsToastNotifier.ShowReminder"); }
    }

    private static string FlagTag(string todoId, string flagId) => $"{todoId}-{flagId}"; // 32 + 1 + 8; tags may be 64

    public void ShowInfo(string title, string body, string? action = null, string? tag = null)
    {
        try
        {
            var toast = new ToastContentBuilder();
            if (!string.IsNullOrEmpty(action)) toast.AddArgument("action", action);
            toast.AddText(title).AddText(body);
            if (string.IsNullOrEmpty(tag)) toast.Show();
            else toast.Show(t => { t.Tag = tag; t.Group = InfoGroup; });
        }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "WindowsToastNotifier.ShowInfo"); }
    }

    public void RemoveReminder(string todoId)
    {
        try
        {
            ToastNotificationManagerCompat.History.Remove(todoId, ReminderGroup);
            // And every flag's revisit for it (their tags start with the task id).
            foreach (var shown in ToastNotificationManagerCompat.History.GetHistory())
            {
                if (shown.Group == ReminderGroup && shown.Tag.StartsWith(todoId + "-", StringComparison.Ordinal))
                    ToastNotificationManagerCompat.History.Remove(shown.Tag, ReminderGroup);
            }
        }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "WindowsToastNotifier.RemoveReminder"); }
    }

    private void OnToastActivated(ToastNotificationActivatedEventArgsCompat e)
    {
        try
        {
            ToastArguments args = ToastArguments.Parse(e.Argument);
            if (!args.TryGetValue("action", out string? action) || string.IsNullOrEmpty(action)) return;
            args.TryGetValue("id", out string? id);
            args.TryGetValue("flag", out string? flag);
            string? snooze = e.UserInput.TryGetValue(SnoozeInput, out object? value) ? value as string : null;
            Activated?.Invoke(new NotificationActivation(action, string.IsNullOrEmpty(id) ? null : id, snooze,
                string.IsNullOrEmpty(flag) ? null : flag));
        }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "WindowsToastNotifier.OnToastActivated"); }
    }

    // The compat shim names the sender after the .exe ("remembar"). Correct it on the AppUserModelId key the shim
    // just wrote (our own identity, under HKCU), mirroring the shim's AUMID: the exe path with forward slashes.
    private static void NameTheSender()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.CurrentUser
                .OpenSubKey($@"SOFTWARE\Classes\AppUserModelId\{exe.Replace('\\', '/')}", writable: true);
            key?.SetValue("DisplayName", DevChrome.Active ? "Remembar (Dev)" : "Remembar");
        }
        catch { /* cosmetic */ }
    }
}
