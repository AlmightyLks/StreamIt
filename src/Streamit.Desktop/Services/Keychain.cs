// Credential store backends vendored from https://github.com/kerem-acer/latchkey (MIT License).
// See Services/CredentialStore/ for the platform implementations.

namespace Streamit.Desktop.Services;

using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Streamit.Desktop.Services.CredentialStore;
using Streamit.Desktop.Services.CredentialStore.Linux;
using Streamit.Desktop.Services.CredentialStore.Mac;
using Streamit.Desktop.Services.CredentialStore.Windows;

/// <summary>
/// Keeps stream keys in the operating system's credential store: Windows Credential Manager, the
/// macOS Keychain, or the Linux Secret Service. When none is available, keys are kept for this
/// session only, and <see cref="Problem"/> says so.
/// </summary>
public sealed class Keychain
{
    private const string ServiceName = "app.streamit.desktop";
    private const string DisplayName = "Streamit";
    private const int StackAllocThreshold = 256;

    private readonly ISecretBackend _backend;
    private readonly ArrayPool<byte> _pool = ArrayPool<byte>.Shared;

    /// <summary>Why keys can't be saved for good, or null when the system's store is in use.</summary>
    public string? Problem { get; }

    public Keychain()
    {
        _backend = PickBackend();

        if (!_backend.IsAvailable)
        {
            Problem = "The system's credential store is not available. "
                + "Stream keys are kept for this session only and not saved.";
            _backend = new InMemoryBackend();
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
    public Task<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var bytes = _backend.Retrieve(ServiceName, name);
            if (bytes is null)
                return Task.FromResult<string?>(null);

            try
            {
                return Task.FromResult<string?>(Encoding.UTF8.GetString(bytes));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        catch (KeychainException)
        {
            return Task.FromResult<string?>(null);
        }
    }

    /// <summary>Saves a secret by its name, or keeps it for the session when there is no store.</summary>
    public Task SetSecretAsync(string name, string secret, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(secret);

        var maxBytes = Encoding.UTF8.GetMaxByteCount(secret.Length);
        var rented = _pool.Rent(maxBytes);
        try
        {
            var written = Encoding.UTF8.GetBytes(secret, rented);
            _backend.Store(ServiceName, name, rented.AsSpan(0, written), DisplayName);
        }
        catch (KeychainException)
        {
            // Without a store the key only lives in memory; the UI says so through Problem.
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rented.AsSpan(0, maxBytes));
            _pool.Return(rented);
        }
        return Task.CompletedTask;
    }

    /// <summary>Forgets a secret by its name, when one is saved.</summary>
    public Task DeleteSecretAsync(string name, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            _backend.Remove(ServiceName, name);
        }
        catch (KeychainException)
        {
        }
        return Task.CompletedTask;
    }

    /// <summary>Picks the native backend for the current OS.</summary>
    internal static ISecretBackend PickBackend()
    {
        if (OperatingSystem.IsWindows())
            return new WindowsCredentialBackend();
        if (OperatingSystem.IsMacOS())
            return new MacKeychainBackend();
        if (OperatingSystem.IsLinux())
            return new SecretServiceBackend();
        return new InMemoryBackend();
    }

    private static string KeyName(string platform) => $"{platform}.stream-key";
}
