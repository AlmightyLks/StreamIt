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
    public async Task<string?> GetAsync(string platform, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _store.GetAsync(Key(platform), cancellationToken);
        }
        catch (LatchkeyException)
        {
            return null;
        }
    }

    /// <summary>Saves the key for a platform, or keeps it for the session when there is no store.</summary>
    public async Task SetAsync(string platform, string key, CancellationToken cancellationToken = default)
    {
        try
        {
            await _store.SetAsync(Key(platform), key, cancellationToken);
        }
        catch (LatchkeyException)
        {
            // Without a store the key only lives in memory; the UI says so through Problem.
        }
    }

    /// <summary>Forgets the key for a platform, when one is saved.</summary>
    public async Task DeleteAsync(string platform, CancellationToken cancellationToken = default)
    {
        try
        {
            await _store.DeleteAsync(Key(platform), cancellationToken);
        }
        catch (LatchkeyException)
        {
        }
    }

    private static string Key(string platform) => $"{ServiceName}.{platform}.stream-key";
}
