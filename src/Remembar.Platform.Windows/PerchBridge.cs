using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using Remembar.Claude;
using Remembar.Platform;

namespace Remembar.Platform.Windows;

/// <summary>
/// Windows <see cref="IPerch"/>: perch's control pipe, opened as perch's own CLI opens it (current user only, so a pipe
/// another user squatted under the name is refused; identification, so perch can see who's asking but never act as us).
/// When nothing's listening, perch is started with the request on its command line, as <c>perch.exe</c> by path with
/// each argument passed separately (no shell). Foreground rights are handed over first, so what perch brings forward
/// may take the foreground.
/// </summary>
public sealed class PerchBridge : IPerch
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);
    // Perch waits up to 5 s for its first scan before answering a cold request.
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(10);

    private const int AsfwAny = -1;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    private static string? Exe => PerchProtocol.FindExe(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetEnvironmentVariable("PATH"));

    public bool IsInstalled => Exe is not null;

    public PerchReply Open(string cwd, string sessionId, PerchTarget target)
    {
        AllowSetForegroundWindow(AsfwAny);
        try
        {
            using var pipe = new NamedPipeClientStream(".", PerchProtocol.PipeName(Sid()), PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
            try { pipe.Connect((int)ConnectTimeout.TotalMilliseconds); }
            catch (TimeoutException) { return Start(cwd, sessionId, target); }

            byte[] line = Encoding.UTF8.GetBytes(PerchProtocol.Request(cwd, sessionId, target) + "\n");
            pipe.Write(line, 0, line.Length);
            pipe.Flush();
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            Task<string?> read = reader.ReadLineAsync();
            return read.Wait(ReplyTimeout)
                ? PerchProtocol.ParseReply(read.Result)
                : new PerchReply(false, "Perch is running but didn't answer.", PerchAction.Failed);
        }
        catch (UnauthorizedAccessException)
        {
            return new PerchReply(false, "Perch's pipe belongs to another user; not sending it.", PerchAction.Failed);
        }
        catch (Exception ex) when (ex is IOException or AggregateException or InvalidOperationException)
        {
            Diagnostics.Swallowed(ex, "PerchBridge.Open");
            return new PerchReply(false, "Couldn't reach perch.", PerchAction.Failed);
        }
    }

    // Not running: start it with the request. It answers nobody, so "asked" is all there is to say.
    private static PerchReply Start(string cwd, string sessionId, PerchTarget target)
    {
        if (Exe is not { } exe) return new PerchReply(false, "Perch isn't installed.", PerchAction.Failed);
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
            foreach (string a in PerchProtocol.LaunchArgs(cwd, sessionId, target)) psi.ArgumentList.Add(a);
            using Process? p = Process.Start(psi);
            return p is null
                ? new PerchReply(false, "Perch wouldn't start.", PerchAction.Failed)
                : new PerchReply(true, "", PerchAction.Started);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            Diagnostics.Swallowed(ex, "PerchBridge.Start");
            return new PerchReply(false, "Perch wouldn't start.", PerchAction.Failed);
        }
    }

    private static string Sid()
    {
        try { return WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName; }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException)
        {
            Diagnostics.Swallowed(ex, "PerchBridge.Sid");
            return Environment.UserName;
        }
    }
}
