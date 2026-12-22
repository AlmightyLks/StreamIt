using StreamIt.Desktop.Services;

namespace StreamIt.Tests.Helpers;

/// <summary>Creates keychains whose OS credential store actually persists writes.</summary>
internal static class TestKeychain
{
    /// <summary>
    /// A keychain whose credential store actually works; skips the test when the OS store is
    /// absent or refuses writes, as on headless CI runners.
    /// </summary>
    public static async Task<Keychain> UsableAsync()
    {
        var keychain = new Keychain();
        if (keychain.Problem is not null)
            Assert.Inconclusive($"Credential store not available: {keychain.Problem}");

        var probeKey = $"streamit-test-probe-{Guid.NewGuid():N}";
        await keychain.SetSecretAsync(probeKey, "probe");
        if (keychain.Problem is not null || await keychain.GetSecretAsync(probeKey) is not "probe")
            Assert.Inconclusive("Credential store does not persist writes.");
        await keychain.DeleteSecretAsync(probeKey);

        return keychain;
    }
}
