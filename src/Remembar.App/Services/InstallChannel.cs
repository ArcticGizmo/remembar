using Remembar.Updates;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace Remembar.App.Services;

/// <summary>
/// Works out how this copy got onto the machine, so the updater never rewrites a folder it doesn't own (perch's
/// <c>InstallChannel</c>). Every install route ends at the Velopack Setup.exe (<c>install.ps1</c> only downloads,
/// verifies and runs it), which updates itself. The portable zip can see that a new version exists but is replaced
/// by hand. A dev build has no feed at all. Probed once; a probe that throws counts as not installed, which turns
/// the update UI off rather than showing errors.
/// </summary>
internal static class InstallChannel
{
    private static readonly Lazy<InstallKind> Detected = new(Detect);

    public static InstallKind Kind => Detected.Value;

    /// <summary>True when Remembar may download and apply its own updates.</summary>
    public static bool SelfUpdates => Kind == InstallKind.Installed;

    /// <summary>True when the update feed can be asked at all (false for a dev build).</summary>
    public static bool CanCheck => Kind != InstallKind.NotInstalled;

    /// <summary>What to do about an update already found: the second half of "Version 1.2.3 is available. …".</summary>
    public static string Instruction => Kind switch
    {
        InstallKind.Portable => "This is a portable copy: download the new release and replace it.",
        InstallKind.NotInstalled => "This build isn't installed, so it can't update itself.",
        _ => "Choose Update now to install it and restart.",
    };

    /// <summary>Who installs updates on this channel, for when nothing is pending.</summary>
    public static string OwnershipNote => Kind switch
    {
        InstallKind.Portable => "Remembar looks for new versions every hour; a portable copy is updated by replacing it with the latest release.",
        InstallKind.NotInstalled => "This build isn't installed, so it doesn't look for updates.",
        _ => "Remembar looks for new versions every hour and tells you when one is ready.",
    };

    /// <summary>The Velopack channel this copy was packed on, and so the feed it follows: <c>win</c> (x64) or
    /// <c>win-arm64</c>. Read from the install's own manifest. Null for a dev build.</summary>
    public static string? UpdateChannel => DetectedChannel.Value;

    private static readonly Lazy<string?> DetectedChannel = new(() =>
    {
        if (Kind == InstallKind.NotInstalled) return null;
        try { return VelopackLocator.IsCurrentSet ? VelopackLocator.Current.Channel : null; }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "InstallChannel.UpdateChannel");
            return null;
        }
    });

    public static string Identity => BuildIdentity.Describe(Kind, UpdateChannel);

    /// <summary>The native build's channel when this copy runs emulated and can update itself, else null. A
    /// portable copy can't switch itself any more than it can update.</summary>
    public static string? NativeSwitchChannel => SelfUpdates ? NativeBuild.SwitchChannel() : null;

    /// <summary>
    /// A fresh <see cref="UpdateManager"/> over the GitHub releases, or over the folder <see cref="UpdateFeed.SourceVar"/>
    /// names. Cheap and does no I/O (the network is only touched by check and download), so each caller builds its own.
    /// <paramref name="options"/> null keeps the install's own channel.
    /// </summary>
    public static UpdateManager CreateManager(UpdateOptions? options = null) =>
        new(UpdateFeed.LocalDir is { } dir
                ? new SimpleFileSource(new DirectoryInfo(dir))
                : new GithubSource(UpdateFeed.RepoUrl, null, false),
            options);

    private static InstallKind Detect()
    {
        try
        {
            UpdateManager mgr = CreateManager();
            if (!mgr.IsInstalled) return InstallKind.NotInstalled;
            return mgr.IsPortable ? InstallKind.Portable : InstallKind.Installed;
        }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "InstallChannel.Detect");
            return InstallKind.NotInstalled;
        }
    }
}
