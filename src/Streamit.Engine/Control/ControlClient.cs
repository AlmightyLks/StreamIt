using System.Net.Sockets;
using System.Text.Json;

namespace Streamit.Engine.Control;

/// <summary>Sends commands to a stream running in another process.</summary>
public static class ControlClient
{
    /// <summary>
    /// Sends a command and returns the answer; null when no stream is running at that socket.
    /// <see cref="ControlSocket.Stop"/> returns once the stream has ended.
    /// </summary>
    /// <exception cref="IOException">The stream went away before it answered.</exception>
    public static async Task<ControlReply?> SendAsync(string path, string command, CancellationToken cancellationToken = default)
    {
        using var socket = await ControlSocket.ConnectAsync(path, cancellationToken);
        if (socket is null)
            return null;

        await using var stream = new NetworkStream(socket);
        using var reader = new StreamReader(stream);
        await using var writer = new StreamWriter(stream) { AutoFlush = true };

        await writer.WriteLineAsync(command.AsMemory(), cancellationToken);
        var reply = await reader.ReadLineAsync(cancellationToken) is { } line
            ? JsonSerializer.Deserialize(line, ControlJsonContext.Default.ControlReply)
            : null;
        if (reply is null)
            throw new IOException("The stream ended before it answered.");

        // The stream keeps the connection open until it has ended.
        if (command is ControlSocket.Stop && reply.Error is null)
            try
            {
                await reader.ReadToEndAsync(cancellationToken);
            }
            catch (IOException)
            {
                // Cut off rather than closed: it has ended just the same.
            }

        return reply;
    }
}
