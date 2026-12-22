using System.Net.Sockets;
using Shouldly;
using StreamIt.Engine;
using StreamIt.Engine.Control;
using StreamIt.Tests.Helpers;

namespace StreamIt.Tests;

[TestClass]
public sealed class ControlTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private string Socket => ControlSocket.PathFor(_folder.Path, "test");

    public TestContext TestContext { get; set; } = null!;

    public void Dispose() => _folder.Dispose();

    private Task<ControlServer?> StartAsync(StreamStatus? status = null, bool skips = true, Action? stop = null) => ControlServer.StartAsync(
        Socket, _ => Task.FromResult(status ?? new StreamStatus { Destination = "here" }), () => skips, stop ?? (() => { }), TestContext.CancellationToken);

    private Task<ControlReply?> SendAsync(string command) => ControlClient.SendAsync(Socket, command, TestContext.CancellationToken);

    [TestMethod]
    public async Task Status_ArrivesAsTheStreamGivesIt()
    {
        var status = new StreamStatus
        {
            State = StreamState.WaitingForVideo,
            Destination = "Twitch",
            Uptime = TimeSpan.FromHours(30),
            NowPlaying = "Épisode 1\nwith a line break",
            Position = TimeSpan.FromSeconds(1.5),
            BitrateKbps = 6000.5,
            IsDownloadTooSlow = true,
        };
        await using var server = await StartAsync(status);

        (await SendAsync(ControlSocket.Status)).ShouldBe(new ControlReply(Status: status));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Skip_SaysWhetherThereWasAVideoToSkip(bool skips)
    {
        await using var server = await StartAsync(skips: skips);

        (await SendAsync(ControlSocket.Skip))!.Error.ShouldBe(skips ? null : "There is no video on air to skip right now.");
    }

    [TestMethod]
    public async Task Stop_ReturnsOnceTheStreamHasEnded()
    {
        var asked = new TaskCompletionSource();
        var server = await StartAsync(stop: asked.SetResult);

        var stopping = SendAsync(ControlSocket.Stop);
        await asked.Task.WaitAsync(TestContext.CancellationToken);
        await Task.Delay(50, TestContext.CancellationToken);
        stopping.IsCompleted.ShouldBeFalse();

        await server!.DisposeAsync();
        (await stopping).ShouldBe(new ControlReply());
        File.Exists(Socket).ShouldBeFalse();
    }

    [TestMethod]
    public async Task UnknownCommand_IsAnError()
    {
        await using var server = await StartAsync();

        (await SendAsync("dance"))!.Error.ShouldBe("Unknown command: dance");
    }

    [TestMethod]
    public async Task WithoutAStream_ThereIsNoAnswer() => (await SendAsync(ControlSocket.Status)).ShouldBeNull();

    [TestMethod]
    public async Task ASecondStream_CannotTakeTheSameSocket_ButOneLeftBehindIsReplaced()
    {
        await using (var first = await StartAsync())
        {
            (await StartAsync()).ShouldBeNull();
            (await SendAsync(ControlSocket.Status)).ShouldNotBeNull();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Socket)!);
        await File.WriteAllTextAsync(Socket, "", TestContext.CancellationToken);
        await using var second = await StartAsync();
        (await SendAsync(ControlSocket.Status)).ShouldNotBeNull();
    }

    [TestMethod]
    public async Task OnlyTheUserCanReachTheSocket()
    {
        if (OperatingSystem.IsWindows())
            return;

        await using var server = await StartAsync();

        File.GetUnixFileMode(Path.GetDirectoryName(Socket)!).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [TestMethod]
    public async Task StreamThatClosesWithoutAnswering_IsAnError()
    {
        await using var server = RawServer(async client =>
        {
            using var reader = new StreamReader(new NetworkStream(client));
            await reader.ReadLineAsync(TestContext.CancellationToken);
        });

        (await Should.ThrowAsync<IOException>(() => SendAsync(ControlSocket.Status))).Message.ShouldBe("The stream ended before it answered.");
    }

    [TestMethod]
    public async Task Stop_StreamThatCutsTheConnection_HasEndedJustTheSame()
    {
        // Closing without reading the command cuts the connection rather than closing it.
        await using var server = RawServer(async client =>
        {
            await client.SendAsync("{}\n"u8.ToArray(), TestContext.CancellationToken);
            await Task.Delay(50, TestContext.CancellationToken);
        });

        (await SendAsync(ControlSocket.Stop)).ShouldBe(new ControlReply());
    }

    [TestMethod]
    public async Task Send_Cancelled_Throws()
    {
        await using var server = await StartAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => ControlClient.SendAsync(Socket, ControlSocket.Status, new CancellationToken(true)));
    }

    /// <summary>A stand-in stream that takes one client at the socket and does what <paramref name="serve"/> says.</summary>
    private RawListener RawServer(Func<Socket, Task> serve)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Socket)!);
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(Socket));
        listener.Listen();
        return new RawListener(listener, Task.Run(async () =>
        {
            using var client = await listener.AcceptAsync(TestContext.CancellationToken);
            await serve(client);
        }));
    }

    private sealed class RawListener(Socket listener, Task serving) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await serving;
            listener.Dispose();
        }
    }

    [TestMethod]
    [DataRow("twitch-24_7", true)]
    [DataRow("", false)]
    [DataRow("../other", false)]
    public void IsValidName_TakesOnlyPlainNames(string name, bool valid) => ControlSocket.IsValidName(name).ShouldBe(valid);
}
