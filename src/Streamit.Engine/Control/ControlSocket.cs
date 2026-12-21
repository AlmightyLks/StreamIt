using System.Net.Sockets;

namespace Streamit.Engine.Control;

/// <summary>
/// The commands a running stream takes over a Unix socket, a file only its own user can open.
/// A client sends one command as a line and gets one line of JSON back.
/// </summary>
public static class ControlSocket
{
    public const string Status = "status";
    public const string Skip = "skip";
    public const string Stop = "stop";

    /// <summary>The socket of the stream with this name, inside Streamit's data folder.</summary>
    public static string PathFor(string dataFolder, string name) => Path.Combine(dataFolder, "run", $"{name}.sock");

    /// <summary>Whether a name can be part of a file name on every system.</summary>
    public static bool IsValidName(string name) =>
        name.Length is > 0 and <= 32 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Connects to the stream behind a socket; null when none is running there.</summary>
    internal static async Task<Socket?> ConnectAsync(string path, CancellationToken cancellationToken)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellationToken);
            return socket;
        }
        catch (SocketException)
        {
            // No socket there, or one left behind by a stream that was killed.
            socket.Dispose();
            return null;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
