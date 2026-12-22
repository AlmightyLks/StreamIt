using Shouldly;
using StreamIt.Desktop.Services;
using StreamIt.Engine.Twitch;
using StreamIt.Tests.Helpers;

namespace StreamIt.Tests;

[TestClass]
public sealed class TwitchKeychainStoreTests
{
    private static TwitchSignIn CreateSignIn() => new(
        AccessToken: "oauth:test",
        ExpiresAt: DateTimeOffset.UtcNow.AddHours(1),
        RefreshToken: "refresh-test",
        UserId: "12345",
        Login: "testuser",
        DisplayName: "Test User");

    [TestMethod]
    public async Task SaveThenLoad_RoundTrips()
    {
        var keychain = await TestKeychain.UsableAsync();
        var store = new TwitchKeychainStore(keychain);
        var signIn = CreateSignIn();

        await store.SaveAsync(signIn, CancellationToken.None);
        var loaded = await store.LoadAsync(CancellationToken.None);

        loaded.ShouldNotBeNull();
        loaded.AccessToken.ShouldBe(signIn.AccessToken);
        loaded.RefreshToken.ShouldBe(signIn.RefreshToken);
        loaded.UserId.ShouldBe(signIn.UserId);
        loaded.Login.ShouldBe(signIn.Login);

        await store.DeleteAsync(CancellationToken.None);
    }

    [TestMethod]
    public async Task Load_NoSignIn_ReturnsNull()
    {
        var keychain = await TestKeychain.UsableAsync();
        var store = new TwitchKeychainStore(keychain);

        // Ensure it's cleared first.
        await store.DeleteAsync(CancellationToken.None);

        var loaded = await store.LoadAsync(CancellationToken.None);

        loaded.ShouldBeNull();
    }

    [TestMethod]
    public async Task Delete_RemovesSignIn()
    {
        var keychain = await TestKeychain.UsableAsync();
        var store = new TwitchKeychainStore(keychain);

        await store.SaveAsync(CreateSignIn(), CancellationToken.None);
        await store.DeleteAsync(CancellationToken.None);
        var loaded = await store.LoadAsync(CancellationToken.None);

        loaded.ShouldBeNull();
    }

    [TestMethod]
    public async Task Save_Upserts_ExistingSignIn()
    {
        var keychain = await TestKeychain.UsableAsync();
        var store = new TwitchKeychainStore(keychain);

        var first = CreateSignIn() with { AccessToken = "oauth:first" };
        var second = CreateSignIn() with { AccessToken = "oauth:second" };

        await store.SaveAsync(first, CancellationToken.None);
        await store.SaveAsync(second, CancellationToken.None);
        var loaded = await store.LoadAsync(CancellationToken.None);

        loaded!.AccessToken.ShouldBe("oauth:second");

        await store.DeleteAsync(CancellationToken.None);
    }

    [TestMethod]
    public async Task LockAsync_ReturnsDisposable()
    {
        var keychain = await TestKeychain.UsableAsync();
        var store = new TwitchKeychainStore(keychain);

        var lockHandle = await store.LockAsync(CancellationToken.None);

        lockHandle.ShouldNotBeNull();
        await lockHandle.DisposeAsync();
    }
}
