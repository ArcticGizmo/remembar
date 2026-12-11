namespace Remembar.App.Services;

/// <summary>Where a running update is: a caption for the stage and the download percent (0–100), or null when the
/// stage has no measurable progress.</summary>
internal readonly record struct UpdateProgress(string Caption, int? Percent);

/// <summary>
/// The in-app updater as the windows see it (Settings → About), behind an interface so the headless renderer can
/// pose every state of it without a Velopack install. <see cref="UpdateService"/> is the real one.
/// </summary>
internal interface IUpdater
{
    /// <summary>The "what am I running" line, e.g. <c>Windows ARM64 · win-arm64 channel</c>.</summary>
    string Identity { get; }

    /// <summary>Set when updates come from a local test folder rather than GitHub.</summary>
    string? FeedWarning { get; }

    /// <summary>False for a dev build, which has no update feed to ask.</summary>
    bool CanCheck { get; }

    /// <summary>True when this copy may download and apply its own updates (a Setup.exe install; not the portable zip).</summary>
    bool SelfUpdates { get; }

    /// <summary>A newer version found and not yet applied, or null.</summary>
    string? PendingVersion { get; }

    /// <summary>The update running now, or null.</summary>
    UpdateProgress? Progress { get; }

    /// <summary>The result of the last check asked for by hand ("You're on the latest version", "Couldn't check:
    /// …"), or null. Cleared when an update is found or starts.</summary>
    string? Status { get; }

    /// <summary>When the feed was last asked (successfully), or null if it hasn't been since start.</summary>
    DateTime? LastCheckedLocal { get; }

    /// <summary>True for an x64 install on ARM64 Windows: it can move to the native build.</summary>
    bool CanSwitchToNative { get; }

    /// <summary>Explains who installs updates for this copy, for when nothing is pending.</summary>
    string OwnershipNote { get; }

    /// <summary>Anything above changed. Raised on the UI thread.</summary>
    event Action? Changed;

    /// <summary>Asks the feed now. <paramref name="notify"/> also reports the outcome as a notification (from the
    /// tray, where there's no window to show it in).</summary>
    void Check(bool notify);

    /// <summary>Downloads and applies the pending update, then restarts. On a portable copy, explains instead.</summary>
    void UpdateNow();

    /// <summary>Moves an emulated x64 install to the native ARM64 build, then restarts.</summary>
    void SwitchToNative();
}
