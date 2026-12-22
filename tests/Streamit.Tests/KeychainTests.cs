using Shouldly;
using Streamit.Desktop.Services;
using Streamit.Tests.Helpers;

namespace Streamit.Tests;

[TestClass]
public sealed class KeychainTests
{
    [TestMethod]
    public async Task SetThenGet_RoundTrips()
    {
        var keychain = await TestKeychain.UsableAsync();
        var key = $"test-{Guid.NewGuid():N}";

        await keychain.SetSecretAsync(key, "secret-value");
        var retrieved = await keychain.GetSecretAsync(key);

        retrieved.ShouldBe("secret-value");

        await keychain.DeleteSecretAsync(key);
    }

    [TestMethod]
    public async Task Get_MissingKey_ReturnsNull()
    {
        var keychain = new Keychain();

        var result = await keychain.GetSecretAsync($"nonexistent-{Guid.NewGuid():N}");

        result.ShouldBeNull();
    }

    [TestMethod]
    public async Task Delete_ThenGet_ReturnsNull()
    {
        var keychain = await TestKeychain.UsableAsync();
        var key = $"test-{Guid.NewGuid():N}";

        await keychain.SetSecretAsync(key, "value");
        await keychain.DeleteSecretAsync(key);
        var retrieved = await keychain.GetSecretAsync(key);

        retrieved.ShouldBeNull();
    }

    [TestMethod]
    public async Task Delete_MissingKey_DoesNotThrow()
    {
        var keychain = new Keychain();

        await keychain.DeleteSecretAsync($"nonexistent-{Guid.NewGuid():N}");
    }

    [TestMethod]
    public async Task Set_Upserts_ExistingKey()
    {
        var keychain = await TestKeychain.UsableAsync();
        var key = $"test-{Guid.NewGuid():N}";

        await keychain.SetSecretAsync(key, "first");
        await keychain.SetSecretAsync(key, "second");
        var retrieved = await keychain.GetSecretAsync(key);

        retrieved.ShouldBe("second");

        await keychain.DeleteSecretAsync(key);
    }

    [TestMethod]
    public async Task PlatformKey_UsesStreamKeySuffix()
    {
        var keychain = await TestKeychain.UsableAsync();

        await keychain.SetAsync("Twitch", "twitch-key-value");
        var viaPlatform = await keychain.GetAsync("Twitch");
        var viaSecret = await keychain.GetSecretAsync("Twitch.stream-key");

        viaPlatform.ShouldBe("twitch-key-value");
        viaSecret.ShouldBe("twitch-key-value");

        await keychain.DeleteAsync("Twitch");
    }

    [TestMethod]
    public async Task DeletePlatform_RemovesStreamKey()
    {
        var keychain = await TestKeychain.UsableAsync();

        await keychain.SetAsync("YouTube", "yt-key");
        await keychain.DeleteAsync("YouTube");
        var retrieved = await keychain.GetAsync("YouTube");

        retrieved.ShouldBeNull();
    }

    [TestMethod]
    public async Task EmptySecret_RoundTrips()
    {
        var keychain = await TestKeychain.UsableAsync();
        var key = $"test-{Guid.NewGuid():N}";

        await keychain.SetSecretAsync(key, "");
        var retrieved = await keychain.GetSecretAsync(key);

        retrieved.ShouldBe("");

        await keychain.DeleteSecretAsync(key);
    }

    [TestMethod]
    public async Task UnicodeSecret_RoundTrips()
    {
        var keychain = await TestKeychain.UsableAsync();
        var key = $"test-{Guid.NewGuid():N}";
        const string value = "sëcrët-🔑-日本語";

        await keychain.SetSecretAsync(key, value);
        var retrieved = await keychain.GetSecretAsync(key);

        retrieved.ShouldBe(value);

        await keychain.DeleteSecretAsync(key);
    }

    [TestMethod]
    public async Task LongSecret_RoundTrips()
    {
        var keychain = await TestKeychain.UsableAsync();
        var key = $"test-{Guid.NewGuid():N}";
        var value = new string('x', 2000);

        await keychain.SetSecretAsync(key, value);
        var retrieved = await keychain.GetSecretAsync(key);

        retrieved.ShouldBe(value);

        await keychain.DeleteSecretAsync(key);
    }
}
