// Vendored from https://github.com/kerem-acer/latchkey (MIT License).
// Stripped to only what Streamit needs: no backend selection, no unused backends.

namespace Streamit.Desktop.Services.CredentialStore;

/// <summary>Base type for credential store failures.</summary>
public class KeychainException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>No usable credential store is available on this machine.</summary>
public sealed class KeychainBackendUnavailableException(string message)
    : KeychainException(message);

/// <summary>A value exceeded a hard backend limit (e.g. the Windows credential blob size).</summary>
public sealed class KeychainValueTooLargeException(string message)
    : KeychainException(message);
