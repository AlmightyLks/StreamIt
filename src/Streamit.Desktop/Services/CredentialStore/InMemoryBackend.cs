// Vendored from https://github.com/kerem-acer/latchkey (MIT License).

namespace Streamit.Desktop.Services.CredentialStore;

using System.Collections.Concurrent;

/// <summary>
/// Thread-safe, in-process, non-persistent backend. Used as fallback when no OS
/// credential store is available; never survives the process.
/// </summary>
internal sealed class InMemoryBackend : ISecretBackend
{
    private readonly ConcurrentDictionary<(string Service, string Key), byte[]> _store = new();

    public bool IsAvailable => true;

    public void Store(string service, string key, ReadOnlySpan<byte> value, string label) =>
        _store[(service, key)] = value.ToArray();

    public byte[]? Retrieve(string service, string key) =>
        _store.TryGetValue((service, key), out var value) ? (byte[])value.Clone() : null;

    public bool Remove(string service, string key) => _store.TryRemove((service, key), out _);
}
