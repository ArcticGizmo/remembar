using System.ComponentModel;
using System.Diagnostics;
using Remembar.Claude;
using Remembar.Platform;

namespace Remembar.Platform.Windows;

/// <summary>
/// Windows <see cref="IClaudeLauncher"/> (perch's <c>SessionLauncher</c>): a Windows Terminal tab running
/// <c>cmd /k</c>, which keeps the window open when claude exits, falling back to a plain console window when Windows
/// Terminal isn't there or won't start. <c>claude</c>, <c>wt</c> and <c>cmd</c> are absolute paths, so nothing is looked
/// up in the session's folder (a repo Remembar didn't write).
/// </summary>
public sealed class ClaudeLauncher : IClaudeLauncher
{
    public LaunchOutcome Launch(string cwd, string claudeArgs, string? configDir, string? prompt)
    {
        if (string.IsNullOrWhiteSpace(cwd) || !Directory.Exists(cwd)) return LaunchOutcome.NoFolder;
        if (ExecutableSearch.Find("claude") is not { } claude) return LaunchOutcome.NoClaude;
        if (ClaudeCommand.WindowsCmdLine(claude, claudeArgs, configDir, prompt) is not { } cmdLine) return LaunchOutcome.Unsafe;

        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        // wt ignores the parent's working directory; -d sets the tab's.
        if (ExecutableSearch.Find("wt") is { } wt
            && TryStart(new ProcessStartInfo(wt, $"-d {ClaudeCommand.WindowsTerminalStartDir(cwd)} {Quote(cmd)} /k {cmdLine}") { UseShellExecute = true }))
            return LaunchOutcome.Started;
        return TryStart(new ProcessStartInfo(cmd, $"/k {cmdLine}") { UseShellExecute = true, WorkingDirectory = cwd })
            ? LaunchOutcome.Started
            : LaunchOutcome.Failed;
    }

    private static string Quote(string path) => path.Contains(' ') ? $"\"{path}\"" : path;

    private static bool TryStart(ProcessStartInfo psi)
    {
        try
        {
            using Process? p = Process.Start(psi);
            return p is not null || psi.UseShellExecute; // ShellExecute through an execution alias may hand back no process
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Diagnostics.Swallowed(ex, "ClaudeLauncher.TryStart");
            return false;
        }
    }
}
