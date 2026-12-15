using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Remembar.Markdown;

namespace Remembar.Platform.Windows;

/// <summary>
/// Windows <see cref="ILinkOpener"/>: the shell opens a web address or a file (in its default app) or a folder (in
/// Explorer). A program, script or shortcut is never run from a note: Explorer opens on its folder with it selected.
/// A path on a dead network share can take many seconds to answer, so call this off the UI thread.
/// </summary>
public sealed class LinkOpener : ILinkOpener
{
    public OpenOutcome Open(string target)
    {
        (LinkKind kind, string resolved) = LinkTargets.Resolve(target);
        switch (kind)
        {
            case LinkKind.Web:
                return Shell(resolved) ? OpenOutcome.Opened : OpenOutcome.Failed;
            case LinkKind.Path:
                string path = Environment.ExpandEnvironmentVariables(resolved);
                if (Directory.Exists(path)) return Shell(path) ? OpenOutcome.Opened : OpenOutcome.Failed;
                if (!File.Exists(path)) return OpenOutcome.Missing;
                if (LinkTargets.ShouldReveal(path)) return Select(path);
                return Shell(path) ? OpenOutcome.Opened : OpenOutcome.Failed;
            default:
                return OpenOutcome.NotALink;
        }
    }

    public OpenOutcome OpenInNewWindow(string target)
    {
        (LinkKind kind, string resolved) = LinkTargets.Resolve(target);
        if (kind != LinkKind.Web || !Uri.TryCreate(resolved, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
            return Open(target);
        if (DefaultBrowser() is { } exe && LinkTargets.NewWindowSwitch(exe) is { } newWindow)
        {
            // The address as one escaped argument after the switch: it starts "http", so it can't be read as another switch.
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            psi.ArgumentList.Add(newWindow);
            psi.ArgumentList.Add(uri.AbsoluteUri);
            if (Start(psi)) return OpenOutcome.Opened;
        }
        return Open(target);
    }

    private const int AssocfIsProtocol = 0x1000;
    private const int AssocstrExecutable = 2;

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(int flags, int str, string assoc, string? extra, [Out] char[]? output, ref uint length);

    // The program that opens https links: the default browser, as the shell resolves it (whichever registry key holds it).
    private static string? DefaultBrowser()
    {
        var buffer = new char[1024];
        uint length = (uint)buffer.Length;
        if (AssocQueryString(AssocfIsProtocol, AssocstrExecutable, "https", "open", buffer, ref length) != 0 || length <= 1) return null;
        string exe = new string(buffer, 0, (int)length - 1);
        return File.Exists(exe) ? exe : null;
    }

    public OpenOutcome Reveal(string target)
    {
        (LinkKind kind, string resolved) = LinkTargets.Resolve(target);
        if (kind != LinkKind.Path) return OpenOutcome.NotALink;
        string path = Environment.ExpandEnvironmentVariables(resolved).TrimEnd('\\');
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            // The file's gone, but its folder may still be there: open that.
            string? parent = Path.GetDirectoryName(path);
            return parent is not null && Directory.Exists(parent) && Shell(parent) ? OpenOutcome.Revealed : OpenOutcome.Missing;
        }
        return Select(path);
    }

    private static OpenOutcome Select(string path)
    {
        if (path.Contains('"')) return OpenOutcome.Failed; // can't be quoted (and Windows paths never hold one)
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        return Start(new ProcessStartInfo(explorer, $"/select,\"{path}\"") { UseShellExecute = false })
            ? OpenOutcome.Revealed
            : OpenOutcome.Failed;
    }

    private static bool Shell(string target) => Start(new ProcessStartInfo(target) { UseShellExecute = true });

    private static bool Start(ProcessStartInfo psi)
    {
        try
        {
            using Process? _ = Process.Start(psi);
            return true; // ShellExecute often hands back no process (the app was already running)
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Diagnostics.Swallowed(ex, "LinkOpener.Start");
            return false;
        }
    }
}
