using Latchkey;

namespace Streamit.Desktop.Services;

/// <summary>
/// Keeps stream keys in the operating system's credential store: Windows Credential Manager, the
/// macOS Keychain, or the Linux Secret Service. When none is available, keys are kept for this
/// session only, and <see cref="Problem"/> says so.
/// </summary>
public sealed class Keychain
{
    private const string ServiceName = "app.streamit.desktop";
    private readonly ILatchkey _store;

    /// <summary>Why keys can't be saved for good, or null when the system's store is in use.</summary>
    public string? Problem { get; }

    public Keychain()
    {
        try
        {
            _store = LatchkeyFactory.Create(new LatchkeyOptions { ServiceName = ServiceName, DisplayName = "Streamit" });

            // Say what's wrong up front, not when the first key is saved. Asking for a key that
            // isn't there touches the store without creating anything.
            _store.Contains("probe");
        }
        catch (LatchkeyException e)
        {
            Problem = $"The system's credential store is not available ({e.Message}). "
                + "Stream keys are kept for this session only and not saved.";
            _store = LatchkeyFactory.Create(new LatchkeyOptions
            {
                ServiceName = ServiceName,
                Backend = LatchkeyBackend.InMemory,
            });
        }
    }

    /// <summary>The saved key for a platform, or null when none is saved.</summary>
    public Task<string?> GetAsync(string platform, CancellationToken cancellationToken = default) =>
        GetSecretAsync(KeyName(platform), cancellationToken);

    /// <summary>Saves the key for a platform, or keeps it for the session when there is no store.</summary>
    public Task SetAsync(string platform, string key, CancellationToken cancellationToken = default) =>
        SetSecretAsync(KeyName(platform), key, cancellationToken);

    /// <summary>Forgets the key for a platform, when one is saved.</summary>
    public Task DeleteAsync(string platform, CancellationToken cancellationToken = default) =>
        DeleteSecretAsync(KeyName(platform), cancellationToken);

    /// <summary>A saved secret by its name, or null when none is saved.</summary>
    public async Task<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _store.GetAsync(Entry(name), cancellationToken);
        }
        catch (LatchkeyException)
        {
            return null;
        }
    }

    /// <summary>Saves a secret by its name, or keeps it for the session when there is no store.</summary>
    public async Task SetSecretAsync(string name, string secret, CancellationToken cancellationToken = default)
    {
        try
        {
            await _store.SetAsync(Entry(name), secret, cancellationToken);
        }
        catch (LatchkeyException)
        {
            // Without a store the key only lives in memory; the UI says so through Problem.
        }
    }

    /// <summary>Forgets a secret by its name, when one is saved.</summary>
    public async Task DeleteSecretAsync(string name, CancellationToken cancellationToken = default)
    {
        try
        {
            await _store.DeleteAsync(Entry(name), cancellationToken);
        }
        catch (LatchkeyException)
        {
        }
    }

    private static string KeyName(string platform) => $"{platform}.stream-key";

    private static string Entry(string name) => $"{ServiceName}.{name}";
}
