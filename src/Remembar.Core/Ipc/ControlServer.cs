using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Remembar.Ipc;

/// <summary>
/// Listens on the control pipe and hands each request to a <see cref="ControlHandler"/> on the tray's UI thread: the only
/// way in from outside the process. Several connections at once (perch holds a <c>watch</c> open while <c>remembar
/// done</c> comes and goes), each on its own task.
/// </summary>
/// <remarks>
/// <para><b>Threading.</b> Accepting, reading and writing happen off the UI thread; anything that touches the store goes
/// through <c>invoke</c>, which the tray points at its dispatcher. <see cref="Publish"/> is called on the UI thread.</para>
/// <para><b>Watch.</b> A watcher gets a snapshot at once, then a fresh one after every <see cref="Publish"/> that changed
/// what it would say (the tray publishes on every store change and every reminder tick, since buckets move with the
/// clock). Each watcher holds only the newest unsent line, so a slow reader skips to the present rather than piling up.</para>
/// <para><b>Security.</b> The pipe name carries the logon session id, and <see cref="PipeOptions.CurrentUserOnly"/>
/// limits it to this user: anything that can connect could already edit <c>todos.json</c> itself.</para>
/// </remarks>
public sealed class ControlServer : IDisposable
{
    private readonly ControlEndpoint _endpoint;
    private readonly ControlHandler _handler;
    private readonly Func<Action, Task> _invoke;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly List<Channel<string>> _watchers = [];
    private Task? _accepting;
    private bool _disposed;

    /// <param name="invoke">Runs an action on the thread that owns the store and completes when it has. The tray passes
    /// its UI dispatcher.</param>
    public ControlServer(ControlEndpoint endpoint, ControlHandler handler, Func<Action, Task> invoke)
    {
        _endpoint = endpoint;
        _handler = handler;
        _invoke = invoke;
    }

    public void Start()
    {
        if (_accepting is not null) return;
        _accepting = Task.Run(AcceptLoop);
    }

    /// <summary>Something may have changed: send every watcher the current snapshot (each skips it if it's what that
    /// watcher last saw). Call on the thread <c>invoke</c> runs on.</summary>
    public void Publish()
    {
        Channel<string>[] watchers;
        lock (_gate)
        {
            if (_watchers.Count == 0) return;
            watchers = [.. _watchers];
        }
        string line = SnapshotLine();
        foreach (var w in watchers) w.Writer.TryWrite(line);
    }

    private string SnapshotLine() => JsonSerializer.Serialize(_handler.Snapshot(), IpcJson.Snapshot);

    private async Task AcceptLoop()
    {
        var pause = TimeSpan.FromMilliseconds(250);
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(_endpoint.PipeName, PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                var connected = pipe;
                pipe = null; // the connection owns it now
                _ = Task.Run(() => ServeAsync(connected));
                pause = TimeSpan.FromMilliseconds(250);
            }
            catch (OperationCanceledException) { pipe?.Dispose(); return; }
            catch (Exception ex)
            {
                pipe?.Dispose();
                // Never let one bad connection end the loop (the CLI would stop working for the tray's life), but pause,
                // longer each time, so a persistent failure can neither spin the CPU nor flood the log.
                Diagnostics.Swallowed(ex, "ControlServer.Accept");
                try { await Task.Delay(pause, _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                pause = TimeSpan.FromTicks(Math.Min(pause.Ticks * 2, TimeSpan.FromMinutes(1).Ticks));
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        await using var _ = pipe;
        try
        {
            var reader = new LineReader(pipe);
            string? line = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line)) return;

            ControlRequest? request;
            try { request = JsonSerializer.Deserialize(line, IpcJson.Request); }
            catch (JsonException) { request = null; }
            if (request is null)
            {
                await WriteAsync(pipe, JsonSerializer.Serialize(ControlResponse.Failure(ExitCode.BadUsage, "Malformed request."), IpcJson.Response)).ConfigureAwait(false);
                return;
            }

            if (request.Command == ControlRequest.Watch)
            {
                await WatchAsync(pipe, reader).ConfigureAwait(false);
                return;
            }

            ControlResponse response = ControlResponse.Failure(ExitCode.Failed, "The tray didn't answer.");
            await _invoke(() => response = Invoke(request)).ConfigureAwait(false);
            await WriteAsync(pipe, JsonSerializer.Serialize(response, IpcJson.Response)).ConfigureAwait(false);
            // Let the client read before the pipe is torn down under it.
            if (OperatingSystem.IsWindows())
            {
                try { pipe.WaitForPipeDrain(); } catch (IOException) { /* the client went before reading */ }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
        catch (IOException) { /* the client hung up */ }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "ControlServer.Serve"); }
    }

    // A throw becomes a failure reply rather than escaping onto the UI thread, where it would take the tray down.
    private ControlResponse Invoke(ControlRequest request)
    {
        try { return _handler.Handle(request); }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "ControlServer.Invoke");
            return ControlResponse.Failure(ExitCode.Failed, ex.Message);
        }
    }

    private async Task WatchAsync(NamedPipeServerStream pipe, LineReader reader)
    {
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest, // every line is the whole list, so only the newest matters
            SingleReader = true,
        });
        // Registered and seeded in one step on the store's thread, so no Publish can fall between the two.
        await _invoke(() =>
        {
            lock (_gate) _watchers.Add(channel);
            channel.Writer.TryWrite(SnapshotLine());
        }).ConfigureAwait(false);

        using var gone = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        // The client says nothing more after its request; a read that ends means it has hung up.
        _ = Task.Run(async () =>
        {
            try { await reader.ReadLineAsync(gone.Token).ConfigureAwait(false); }
            catch (Exception) { /* hung up, or shutting down: either way, stop */ }
            try { gone.Cancel(); } catch (ObjectDisposedException) { }
        });

        try
        {
            string? last = null;
            while (await channel.Reader.WaitToReadAsync(gone.Token).ConfigureAwait(false))
            {
                while (channel.Reader.TryRead(out string? line))
                {
                    if (line == last) continue;
                    await WriteAsync(pipe, line, gone.Token).ConfigureAwait(false);
                    last = line;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        finally
        {
            lock (_gate) _watchers.Remove(channel);
        }
    }

    private static async Task WriteAsync(Stream pipe, string line, CancellationToken ct = default)
    {
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), ct).ConfigureAwait(false);
        await pipe.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        // Cancelling unblocks the accept; never wait long, shutdown mustn't hang on a wedged client.
        try { _accepting?.Wait(TimeSpan.FromMilliseconds(500)); }
        catch (Exception) { /* it ended by cancelling, which is the point */ }
    }
}

/// <summary>Reads newline-framed UTF-8 lines from a stream, keeping whatever followed the last newline for the next read.</summary>
internal sealed class LineReader(Stream stream)
{
    private readonly byte[] _buffer = new byte[4096];
    private readonly MemoryStream _pending = new();

    /// <summary>The next line without its newline; null at the end of the stream (anything unterminated before it is
    /// dropped). Throws <see cref="InvalidDataException"/> on a line past <see cref="ControlProtocol.MaxLine"/>.</summary>
    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        while (true)
        {
            if (TakeLine() is { } line) return line;
            int n = await stream.ReadAsync(_buffer, ct).ConfigureAwait(false);
            if (n == 0) return null;
            _pending.Write(_buffer, 0, n);
            if (_pending.Length > ControlProtocol.MaxLine) throw new InvalidDataException("Line too long.");
        }
    }

    private string? TakeLine()
    {
        byte[] data = _pending.GetBuffer();
        int length = (int)_pending.Length;
        int nl = Array.IndexOf(data, (byte)'\n', 0, length);
        if (nl < 0) return null;
        string line = Encoding.UTF8.GetString(data, 0, nl).TrimEnd('\r');
        int rest = length - nl - 1;
        Buffer.BlockCopy(data, nl + 1, data, 0, rest);
        _pending.SetLength(rest);
        return line;
    }
}
