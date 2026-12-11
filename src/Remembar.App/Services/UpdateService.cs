using Avalonia.Threading;
using Remembar.Platform;
using Remembar.Settings;
using Remembar.Updates;
using Velopack;

namespace Remembar.App.Services;

/// <summary>
/// The in-app updater, ported from perch's: a check at start-up and every hour against the GitHub releases, a check
/// by hand (tray, Settings → About), and "Update now", which downloads, closes everything and restarts into the new
/// version. A found update is kept in <see cref="AppSettings.PendingUpdateVersion"/>, so the tray and Settings still
/// offer it after a restart and its notification isn't shown twice. The Velopack install hooks themselves are in
/// <see cref="Program"/>.
/// </summary>
/// <remarks>
/// Checking works on every installed shape, the portable zip included; only applying is withheld from a copy
/// Remembar doesn't own (<see cref="InstallChannel"/>). Every event is raised on the UI thread. Failures of a
/// background check are quiet; one asked for by hand says what went wrong.
/// </remarks>
internal sealed class UpdateService : IUpdater, IDisposable
{
    /// <summary>The notification action that applies the pending update (an "update available" toast's click).</summary>
    public const string NotificationAction = "update";

    private const string Tag = "update"; // one update notification at a time; each replaces the last
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    private readonly AppSettings _settings;
    private readonly Action _saveSettings;
    private readonly INotifier _notifier;
    private readonly Action _prepareForRestart;
    private readonly DispatcherTimer _timer;

    // Latched while a check-and-apply runs, so a second trigger (the tray, Settings, the toast) can't start a parallel
    // install, and a background check can't start mid-apply.
    private bool _inProgress;

    /// <param name="prepareForRestart">Closes the windows, the strip, the pipe and the single-instance claim. Runs only
    /// once the download has landed, so a failed download tears nothing down.</param>
    public UpdateService(AppSettings settings, Action saveSettings, INotifier notifier, Action prepareForRestart)
    {
        _settings = settings;
        _saveSettings = saveSettings;
        _notifier = notifier;
        _prepareForRestart = prepareForRestart;
        _timer = new DispatcherTimer { Interval = CheckInterval };
        _timer.Tick += (_, _) => CheckInBackground();
    }

    public event Action? Changed;

    public string Identity => InstallChannel.Identity;
    public string? FeedWarning => UpdateFeed.Warning;
    public bool CanCheck => InstallChannel.CanCheck;
    public bool SelfUpdates => InstallChannel.SelfUpdates;
    // A dev build can't apply anything, so an update remembered by an installed copy sharing its folder isn't offered.
    public string? PendingVersion => CanCheck && !string.IsNullOrEmpty(_settings.PendingUpdateVersion) ? _settings.PendingUpdateVersion : null;
    public UpdateProgress? Progress { get; private set; }
    public string? Status { get; private set; }
    public DateTime? LastCheckedLocal { get; private set; }
    public bool CanSwitchToNative => InstallChannel.NativeSwitchChannel is not null;
    public string OwnershipNote => InstallChannel.OwnershipNote;

    /// <summary>Checks now and every hour after. Call once, after the tray is built.</summary>
    public void Start()
    {
        if (!CanCheck) return;
        if (PendingVersion is not null) Changed?.Invoke();
        _timer.Start();
        CheckInBackground();
    }

    public void Dispose() => _timer.Stop();

    // ── Checking ─────────────────────────────────────────────────────────────────────────────────────────

    private enum Outcome { UpToDate, Available, Failed }

    private readonly record struct CheckResult(Outcome Outcome, string? Version, string? Error);

    // Velopack's check is a metadata fetch; run it off the UI thread.
    private static async Task<CheckResult> RunCheckAsync()
    {
        try
        {
            UpdateInfo? update = await Task.Run(() => InstallChannel.CreateManager().CheckForUpdatesAsync());
            return update is null
                ? new CheckResult(Outcome.UpToDate, null, null)
                : new CheckResult(Outcome.Available, update.TargetFullRelease.Version.ToString(), null);
        }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "UpdateService.Check");
            return new CheckResult(Outcome.Failed, null, ex.Message);
        }
    }

    // Start-up and hourly: silent, except the first time a version is found.
    private async void CheckInBackground()
    {
        if (_inProgress || !CanCheck) return;
        CheckResult r = await RunCheckAsync();
        if (_inProgress) return; // an update started while this was out
        switch (r.Outcome)
        {
            case Outcome.Available when r.Version is { } v:
                LastCheckedLocal = DateTime.Now;
                MarkAvailable(v, notify: v != PendingVersion);
                break;
            case Outcome.UpToDate:
                LastCheckedLocal = DateTime.Now;
                if (PendingVersion is not null) ClearPending(); // that release was pulled, or it's already in
                else Changed?.Invoke();
                break;
        }
    }

    public async void Check(bool notify)
    {
        if (_inProgress) return;
        if (!CanCheck)
        {
            SetStatus(InstallChannel.OwnershipNote, notify);
            return;
        }
        _inProgress = true;
        Status = "Checking for updates…";
        Changed?.Invoke();
        CheckResult r;
        try { r = await RunCheckAsync(); }
        finally { _inProgress = false; }

        switch (r.Outcome)
        {
            case Outcome.Available when r.Version is { } v:
                LastCheckedLocal = DateTime.Now;
                Status = null;
                MarkAvailable(v, notify: true);
                break;
            case Outcome.UpToDate:
                LastCheckedLocal = DateTime.Now;
                if (PendingVersion is not null) ClearPending();
                SetStatus($"You're on the latest version ({App.AppVersion}).", notify);
                break;
            default:
                SetStatus($"Couldn't check for updates: {r.Error ?? "no reason given"}", notify);
                break;
        }
    }

    private void SetStatus(string status, bool notify)
    {
        Status = status;
        Changed?.Invoke();
        if (notify) _notifier.ShowInfo("Remembar", status, tag: Tag);
    }

    // Records the found version (so it survives a restart and isn't announced twice) and lights every surface. On a
    // self-updating install, clicking the notification applies it.
    private void MarkAvailable(string version, bool notify)
    {
        _settings.PendingUpdateVersion = version;
        _saveSettings();
        Changed?.Invoke();
        if (!notify) return;
        if (SelfUpdates)
            _notifier.ShowInfo($"Remembar {version} is ready", "Click here to update now. Your tasks come with you.",
                action: NotificationAction, tag: Tag);
        else
            _notifier.ShowInfo($"Remembar {version} is available", InstallChannel.Instruction, tag: Tag);
    }

    private void ClearPending()
    {
        _settings.PendingUpdateVersion = null;
        _saveSettings();
        Changed?.Invoke();
    }

    private void Report(UpdateProgress? progress)
    {
        Progress = progress;
        Changed?.Invoke();
    }

    // ── Applying ─────────────────────────────────────────────────────────────────────────────────────────

    public async void UpdateNow()
    {
        if (_inProgress) return;
        if (!SelfUpdates)
        {
            _notifier.ShowInfo("Remembar", PendingVersion is { } v ? $"Version {v} is available. {InstallChannel.Instruction}" : InstallChannel.OwnershipNote, tag: Tag);
            return;
        }
        _inProgress = true;
        Status = null;
        Report(new UpdateProgress("Checking for the update…", null));
        try
        {
            UpdateManager mgr = InstallChannel.CreateManager();
            UpdateInfo? update = await mgr.CheckForUpdatesAsync();
            if (update is null)
            {
                ClearPending();
                Status = $"You're already on the latest version ({App.AppVersion}).";
                return;
            }
            string version = update.TargetFullRelease.Version.ToString();
            await DownloadAndRestartAsync(mgr, update, $"Downloading {version}…", $"Installing {version}: Remembar will restart");
        }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "UpdateService.UpdateNow");
            Status = $"The update failed: {ex.Message}";
            _notifier.ShowInfo("Remembar couldn't update", ex.Message, tag: Tag);
        }
        finally
        {
            // Applying exits the process, so this only runs when there was nothing to apply or it failed: both leave
            // the way open to try again.
            _inProgress = false;
            Report(null);
        }
    }

    /// <summary>
    /// Moves this install to the native build's channel (x64 → <c>win-arm64</c>): downloads the newest release there
    /// and restarts into it, after which the install follows that channel. Usually the same version, a lateral move
    /// Velopack allows with an explicit channel and downgrades allowed; it refuses an ARM64 build older than this one
    /// rather than quietly going backwards.
    /// </summary>
    public async void SwitchToNative()
    {
        if (_inProgress || InstallChannel.NativeSwitchChannel is not { } channel) return;
        _inProgress = true;
        Status = null;
        Report(new UpdateProgress("Looking for the ARM64 build…", null));
        try
        {
            UpdateManager mgr = InstallChannel.CreateManager(new UpdateOptions { ExplicitChannel = channel, AllowVersionDowngrade = true });
            UpdateInfo? update = await mgr.CheckForUpdatesAsync();
            if (update is null)
            {
                Status = "The latest release has no ARM64 build yet. Try again after the next one.";
                return;
            }
            var target = update.TargetFullRelease.Version;
            if (mgr.CurrentVersion is { } current && target < current)
            {
                Status = $"The newest ARM64 build is {target}, older than this {current}. Try again after the next release.";
                return;
            }
            // A pending x64 update is moot: the ARM64 install checks its own channel when it starts.
            await DownloadAndRestartAsync(mgr, update, $"Downloading the ARM64 build ({target})…", "Switching to the ARM64 build: Remembar will restart");
        }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "UpdateService.SwitchToNative");
            Status = $"Couldn't switch to the ARM64 build: {ex.Message}";
        }
        finally
        {
            _inProgress = false;
            Report(null);
        }
    }

    // Download with progress, forget the pending version, close everything, apply and restart (which exits). A failed
    // download throws before anything is closed, leaving the pending version in place.
    private async Task DownloadAndRestartAsync(UpdateManager mgr, UpdateInfo update, string downloading, string installing)
    {
        Report(new UpdateProgress(downloading, 0));
        // Velopack reports from a worker thread, many times per percent; a post landing after the download finished
        // mustn't drag the caption back from "Installing".
        bool downloadDone = false;
        int lastPercent = 0;
        await mgr.DownloadUpdatesAsync(update, pct => Dispatcher.UIThread.Post(() =>
        {
            if (downloadDone || pct == lastPercent) return;
            lastPercent = pct;
            Report(new UpdateProgress(downloading, Math.Clamp(pct, 0, 100)));
        }));
        downloadDone = true;
        Report(new UpdateProgress(installing, null));

        _settings.PendingUpdateVersion = null; // the next start re-detects from scratch
        _saveSettings();

        await Task.Delay(300); // let the caption paint before the UI thread blocks in the apply
        _prepareForRestart();
        mgr.ApplyUpdatesAndRestart(update); // exits the process
    }
}
