using Shouldly;
using Streamit.Engine.Twitch;
using Streamit.Tests.Helpers;

namespace Streamit.Tests.Twitch;

[TestClass]
public sealed class TwitchSignInFileTests : IDisposable
{
    private static readonly TwitchSignIn SignIn = new("secret-access", new DateTimeOffset(2026, 12, 21, 16, 0, 0, TimeSpan.Zero), "secret-refresh", "7", "dev", "Dev");

    private readonly TempFolder _folder = new();
    private readonly TwitchSignInFile _file;

    public TwitchSignInFileTests() => _file = new TwitchSignInFile(_folder.PathTo("data/twitch.json"));

    public TestContext TestContext { get; set; } = null!;
    private CancellationToken Ct => TestContext.CancellationToken;

    public void Dispose() => _folder.Dispose();

    [TestMethod]
    public async Task SaveThenLoad_GivesTheSameSignIn()
    {
        await _file.SaveAsync(SignIn, Ct);

        (await _file.LoadAsync(Ct)).ShouldBe(SignIn);
    }

    [TestMethod]
    public async Task Load_NoFileOrABrokenOne_IsNull()
    {
        (await _file.LoadAsync(Ct)).ShouldBeNull();

        await File.WriteAllTextAsync(_file.Path, "{ not json", Ct);
        (await _file.LoadAsync(Ct)).ShouldBeNull();
    }

    [TestMethod]
    public async Task Delete_RemovesTheFile()
    {
        await _file.SaveAsync(SignIn, Ct);

        await _file.DeleteAsync(Ct);

        File.Exists(_file.Path).ShouldBeFalse();
        (await _file.LoadAsync(Ct)).ShouldBeNull();
    }

    [TestMethod]
    public async Task Save_OnUnix_OnlyTheUserCanReadIt()
    {
        await _file.SaveAsync(SignIn, Ct);

        if (OperatingSystem.IsWindows())
            Assert.Inconclusive("Windows has no Unix file modes.");
        else
            File.GetUnixFileMode(_file.Path).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    [TestMethod]
    public async Task LockAsync_SecondCallerWaitsForTheFirst()
    {
        var other = new TwitchSignInFile(_file.Path); // As another process would open it

        var first = await _file.LockAsync(Ct);
        var second = other.LockAsync(Ct);
        await Task.Delay(300, Ct);
        second.IsCompleted.ShouldBeFalse();

        await first.DisposeAsync();
        await using var _ = await second.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }
}
