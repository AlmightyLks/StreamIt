// Vendored from https://github.com/kerem-acer/latchkey (MIT License).
// Simplified: async-only interface, no sync methods, no byte[] overloads.

namespace Streamit.Desktop.Services.CredentialStore;

/// <summary>
/// A place secrets live. Values are raw bytes; do not assume UTF-8 or any encoding.
/// Implementations must be thread-safe.
/// </summary>
internal interface ISecretBackend
{
    /// <summary>Whether this backend can store and retrieve secrets on this machine right now.</summary>
    bool IsAvailable { get; }

    /// <summary>Stores (upserts) a secret value for the given service and key.</summary>
    void Store(string service, string key, ReadOnlySpan<byte> value, string label);

    /// <summary>Retrieves the raw bytes for a key, or <c>null</c> if it does not exist.</summary>
    byte[]? Retrieve(string service, string key);

    /// <summary>Removes a key. Returns <c>false</c> if it did not exist. Idempotent.</summary>
    bool Remove(string service, string key);
}
