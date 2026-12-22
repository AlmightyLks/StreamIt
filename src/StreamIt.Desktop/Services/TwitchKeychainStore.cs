using StreamIt.Engine.Twitch;

namespace StreamIt.Desktop.Services;

/// <summary>Keeps the Twitch sign-in in the system's credential store, as one entry of JSON.</summary>
public sealed class TwitchKeychainStore(Keychain keychain) : ITwitchSignInStore
{
    private const string Entry = "twitch.sign-in";

    public async Task<TwitchSignIn?> LoadAsync(CancellationToken ct) =>
        await keychain.GetSecretAsync(Entry, ct) is { } json ? TwitchSignIn.FromJson(json) : null;

    public Task SaveAsync(TwitchSignIn signIn, CancellationToken ct) => keychain.SetSecretAsync(Entry, signIn.ToJson(), ct);

    public Task DeleteAsync(CancellationToken ct) => keychain.DeleteSecretAsync(Entry, ct);

    // One app runs at a time, so there is no one to take turns with.
    public Task<IAsyncDisposable> LockAsync(CancellationToken ct) => Task.FromResult<IAsyncDisposable>(new Unlocked());

    private sealed class Unlocked : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
