using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Remembar.Ipc;

/// <summary>How a <see cref="ControlClient.WatchAsync"/> ended.</summary>
public enum WatchEnd
{
    /// <summary>Nothing was listening (no tray).</summary>
    NoTray,
    /// <summary>It was connected, then the tray went (exited, or restarted for an update).</summary>
    Dropped,
    /// <summary>The caller cancelled.</summary>
    Cancelled,
}

/// <summary>
/// The CLI's side of the control pipe: one request and its reply, or a <c>watch</c> stream. Kept beside
/// <see cref="ControlServer"/> so the wire format has one implementation on each side.
/// </summary>
/// <remarks><see cref="Send"/> never throws: every failure (no tray, a hung tray, a garbled reply) comes back as a
/// response carrying the <see cref="ExitCode"/> to exit with, because the caller is a process whose whole job is to
/// turn this into an exit code and a line on stderr.</remarks>
public static class ControlClient
{
    public static ControlResponse Send(ControlEndpoint endpoint, ControlRequest request)
    {
        try
        {
            using NamedPipeClientStream? pipe = Connect(endpoint);
            if (pipe is null) return NoTray();

            pipe.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, IpcJson.Request) + "\n"));
            pipe.Flush();

            string? reply;
            using (var cts = new CancellationTokenSource(ControlProtocol.ReplyTimeout))
            {
                try { reply = new LineReader(pipe).ReadLineAsync(cts.Token).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { return ControlResponse.Failure(ExitCode.Failed, "Remembar didn't answer in time."); }
            }
            if (string.IsNullOrWhiteSpace(reply))
                return ControlResponse.Failure(ExitCode.Failed, "Remembar closed the connection without answering.");
            return JsonSerializer.Deserialize(reply, IpcJson.Response)
                   ?? ControlResponse.Failure(ExitCode.Failed, "Remembar sent an unreadable answer.");
        }
        catch (Exception ex)
        {
            return ControlResponse.Failure(ExitCode.Failed, ex.Message);
        }
    }

    /// <summary>
    /// Asks the tray to <c>watch</c> and hands each line it sends (raw JSON, one snapshot per line) to
    /// <paramref name="onLine"/> until the tray goes or <paramref name="ct"/> is cancelled.
    /// </summary>
    public static async Task<WatchEnd> WatchAsync(ControlEndpoint endpoint, Action<string> onLine, CancellationToken ct)
    {
        NamedPipeClientStream? pipe;
        try { pipe = Connect(endpoint); }
        catch (Exception) { return WatchEnd.NoTray; }
        if (pipe is null) return WatchEnd.NoTray;

        await using (pipe)
        {
            try
            {
                byte[] request = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new ControlRequest { Command = ControlRequest.Watch }, IpcJson.Request) + "\n");
                await pipe.WriteAsync(request, ct).ConfigureAwait(false);
                await pipe.FlushAsync(ct).ConfigureAwait(false);
                var reader = new LineReader(pipe);
                while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    if (line.Length > 0) onLine(line);
                }
                return WatchEnd.Dropped;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return WatchEnd.Cancelled; }
            catch (Exception) when (!ct.IsCancellationRequested) { return WatchEnd.Dropped; }
        }
    }

    private static ControlResponse NoTray() => ControlResponse.Failure(ExitCode.NoTray, "Remembar isn't running.");

    // Null when there's no tray to talk to. The mutex check answers that at once; without it a missing pipe costs the
    // whole connect timeout. Timeout: nothing listening. IOException: the tray dropped us (shutting down). Same answer.
    private static NamedPipeClientStream? Connect(ControlEndpoint endpoint)
    {
        if (endpoint.TrayMutex is { } name && !TrayRunning(name)) return null;
        var pipe = new NamedPipeClientStream(".", endpoint.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            pipe.Connect(ControlProtocol.ConnectTimeout);
            return pipe;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException)
        {
            pipe.Dispose();
            return null;
        }
    }

    private static bool TrayRunning(string mutexName)
    {
        try
        {
            if (!Mutex.TryOpenExisting(mutexName, out Mutex? mutex)) return false;
            mutex.Dispose();
            return true;
        }
        // It exists but we may not open it: something's running, so let the connect decide.
        catch (UnauthorizedAccessException) { return true; }
    }
}
