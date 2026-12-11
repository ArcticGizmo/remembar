using System.Runtime.InteropServices;

namespace Remembar.Updates;

/// <summary>How this copy of Remembar got onto the machine, which decides who owns its updates.</summary>
public enum InstallKind
{
    /// <summary>A Velopack Setup.exe install, however it was fetched (by hand or through <c>install.ps1</c>).
    /// Remembar updates itself.</summary>
    Installed,

    /// <summary>The portable zip, extracted by hand. The user replaces it to update.</summary>
    Portable,

    /// <summary>Not installed at all: a dev build or a bare build output. Nothing to update.</summary>
    NotInstalled,
}

/// <summary>
/// The one-line "what am I running" under the version on Settings → About, e.g. <c>Windows ARM64 · win-arm64
/// channel</c> or <c>Windows x64 (emulated on ARM64) · win channel</c>: the build's architecture (flagging emulation,
/// which is invisible otherwise), how it's installed, and the Velopack channel it updates from. A bug report needs
/// these, and an ARM64 user needs them to see whether the switch to the native build took (see
/// <see cref="NativeBuild"/>). Ported from perch's.
/// </summary>
public static class BuildIdentity
{
    /// <summary>The line for this process.</summary>
    public static string Describe(InstallKind install, string? channel) =>
        Describe(RuntimeInformation.ProcessArchitecture, RuntimeInformation.OSArchitecture, install, channel);

    /// <summary>The pure form.</summary>
    public static string Describe(Architecture process, Architecture machine, InstallKind install, string? channel)
    {
        string platform = process == machine
            ? $"Windows {ArchName(process)}"
            : $"Windows {ArchName(process)} (emulated on {ArchName(machine)})";

        var parts = new List<string>(3) { platform };
        switch (install)
        {
            case InstallKind.NotInstalled:
                parts.Add("not installed (dev build)"); // no package, so no channel to name
                return string.Join(" · ", parts);
            case InstallKind.Portable:
                parts.Add("portable");
                break;
        }
        if (!string.IsNullOrWhiteSpace(channel)) parts.Add($"{channel.Trim()} channel");
        return string.Join(" · ", parts);
    }

    /// <summary>"x64", "ARM64", "x86", "ARM"; anything newer falls back to its enum name.</summary>
    public static string ArchName(Architecture arch) => arch switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "ARM64",
        Architecture.X86 => "x86",
        Architecture.Arm => "ARM",
        _ => arch.ToString(),
    };
}

/// <summary>
/// Whether this copy is an emulated build on a machine that has a native one, and the Velopack channel that native
/// build is published on. Releases ship x64 on the default <c>win</c> channel and ARM64 on
/// <see cref="WindowsArm64Channel"/>; an install follows the channel it was installed from for good, so an x64 copy
/// on an ARM64 PC keeps updating to x64 under emulation unless it's offered the one-time switch.
/// </summary>
/// <remarks><see cref="RuntimeInformation.OSArchitecture"/> is the machine's real architecture even from an emulated
/// .NET process (perch measured <c>process=X64 os=Arm64</c> on an ARM64 laptop).</remarks>
public static class NativeBuild
{
    /// <summary>The Velopack channel the native ARM64 build is packed on (<c>publish.bat</c>, <c>release.yml</c>).</summary>
    public const string WindowsArm64Channel = "win-arm64";

    /// <summary>The channel of this machine's native build when this process runs emulated, else null.</summary>
    public static string? SwitchChannel() =>
        SwitchChannel(RuntimeInformation.ProcessArchitecture, RuntimeInformation.OSArchitecture);

    /// <summary>The pure form: only an x64 process on ARM64 Windows has a native build to move to.</summary>
    public static string? SwitchChannel(Architecture process, Architecture os) =>
        process == Architecture.X64 && os == Architecture.Arm64 ? WindowsArm64Channel : null;
}

/// <summary>
/// <c>REMEMBAR_UPDATE_SOURCE</c>: points the in-app updater at a local folder of Velopack packages (a
/// <c>publish.bat</c> <c>releases\</c>) instead of GitHub, so an update, or the switch to ARM64, can be tried end to
/// end before anything is released. The tray menu and Settings → About both say when it's in force, so a test feed
/// left behind can't go unnoticed.
/// </summary>
public static class UpdateFeed
{
    public const string SourceVar = "REMEMBAR_UPDATE_SOURCE";

    /// <summary>The GitHub repository releases are published to.</summary>
    public const string RepoUrl = "https://github.com/ArcticGizmo/remembar";

    /// <summary>The local folder <see cref="SourceVar"/> names, or null when it's unset or not usable.</summary>
    public static string? LocalDir => LocalDirFrom(Environment.GetEnvironmentVariable(SourceVar));

    /// <summary>A one-line warning that updates come from <see cref="LocalDir"/>, or null when they come from GitHub.</summary>
    public static string? Warning => LocalDir is { } dir ? $"Updates come from {dir} ({SourceVar}), not GitHub" : null;

    /// <summary>Accepts only an absolute path to an existing local folder: not a URL and not a UNC share
    /// (<c>\\server\share</c>), so the variable can't send the updater to another machine.</summary>
    public static string? LocalDirFrom(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string v = value.Trim().Trim('"');
        if (v.StartsWith(@"\\", StringComparison.Ordinal) || v.StartsWith("//", StringComparison.Ordinal)) return null;
        if (!Path.IsPathFullyQualified(v)) return null;
        try { return Directory.Exists(v) ? Path.GetFullPath(v) : null; }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "UpdateFeed.LocalDirFrom");
            return null;
        }
    }
}
