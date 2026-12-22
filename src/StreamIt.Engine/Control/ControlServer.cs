using System.Diagnostics.CodeAnalysis;
using System.Net.Sockets;
using System.Text.Json;

namespace StreamIt.Engine.Control;

/// <summary>Takes commands for the stream running in this process, until disposed.</summary>
public sealed class ControlServer : IAsyncDisposable
{
    /// <summary>A client that connects and says nothing is let go after this long.</summary>
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(5);

    private readonly string _path;
    private readonly Socket _listener;
    private readonly Func<CancellationToken, Task<StreamStatus>> _status;
    private readonly Func<bool> _skip;
    private readonly Action _stop;
    private readonly CancellationTokenSource _closing = new();
    private readonly Task _accepting;

    private ControlServer(string path, Socket listener, Func<CancellationToken, Task<StreamStatus>> status, Func<bool> skip, Action stop)
    {
        (_path, _listener, _status, _skip, _stop) = (path, listener, status, skip, stop);
        _accepting = AcceptAsync();
    }

    /// <summary>Starts taking commands; null when another stream already does at this socket.</summary>
    /// <param name="skip">Skips the video on air; false when there is none to skip.</param>
    /// <param name="stop">Begins to end the stream. The client is told it has ended when this is disposed.</param>
    public static async Task<ControlServer?> StartAsync(
        string path, Func<CancellationToken, Task<StreamStatus>> status, Func<bool> skip, Action stop, CancellationToken cancellationToken = default)
    {
        using (var running = await ControlSocket.ConnectAsync(path, cancellationToken))
            if (running is not null)
                return null;

        // Only the user running the stream may enter the folder, and so reach the socket.
        // Set before the socket is made in it, while the folder is still empty.
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        File.Delete(path); // Left behind by a stream that was killed
        return new ControlServer(path, Listen(path), status, skip, stop);
    }

    [ExcludeFromCodeCoverage(Justification = "Binding only fails when the system refuses a socket, which a test can't arrange.")]
    private static Socket Listen(string path)
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen();
            return listener;
        }
        catch
        {
            listener.Dispose();
            throw;
        }
    }

    private async Task AcceptAsync()
    {
        var answering = new List<Task>();
        while (await NextClientAsync() is { } client)
        {
            answering.RemoveAll(task => task.IsCompleted);
            answering.Add(AnswerAsync(client));
        }

        await Task.WhenAll(answering);
    }

    /// <summary>The next client to connect, or null once closing.</summary>
    [ExcludeFromCodeCoverage(Justification = "Accepting only fails when the system is out of handles, which a test can't arrange.")]
    private async Task<Socket?> NextClientAsync()
    {
        while (true)
            try
            {
                return await _listener.AcceptAsync(_closing.Token);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (SocketException)
            {
                // This client went away again, or the system is out of handles for now.
                await Task.Delay(100);
            }
    }

    private async Task AnswerAsync(Socket client)
    {
        await Task.Yield();
        try
        {
            await using var stream = new NetworkStream(client, ownsSocket: true);
            using var reader = new StreamReader(stream);
            await using var writer = new StreamWriter(stream) { AutoFlush = true };

            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            waiting.CancelAfter(CommandTimeout);
            var command = await reader.ReadLineAsync(waiting.Token);

            var reply = command switch
            {
                ControlSocket.Status => new ControlReply(Status: await _status(_closing.Token)),
                ControlSocket.Skip => new ControlReply(_skip() ? null : "There is no video on air to skip right now."),
                ControlSocket.Stop => new ControlReply(),
                _ => new ControlReply($"Unknown command: {command}"),
            };
            await writer.WriteLineAsync(JsonSerializer.Serialize(reply, ControlJsonContext.Default.ControlReply).AsMemory(), _closing.Token);

            if (command is ControlSocket.Stop)
            {
                _stop();
                // Held open until the stream has ended
                await Task.Delay(Timeout.Infinite, _closing.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch (Exception)
        {
            // A client that fails or leaves must never disturb the stream.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync();
        await _accepting;
        _listener.Dispose();
        File.Delete(_path);
        _closing.Dispose();
    }
}
