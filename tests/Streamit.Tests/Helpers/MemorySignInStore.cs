using Streamit.Engine.Twitch;

namespace Streamit.Tests.Helpers;

/// <summary>Keeps a Twitch sign-in in memory, as the keychain or the sign-in file would.</summary>
public sealed class MemorySignInStore : ITwitchSignInStore
{
    public TwitchSignIn? SignIn { get; set; }

    public Task<TwitchSignIn?> LoadAsync(CancellationToken ct) => Task.FromResult(SignIn);

    public Task SaveAsync(TwitchSignIn signIn, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); // As a real write does
        SignIn = signIn;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken ct)
    {
        SignIn = null;
        return Task.CompletedTask;
    }

    public Task<IAsyncDisposable> LockAsync(CancellationToken ct) => Task.FromResult<IAsyncDisposable>(new Unlocked());

    private sealed class Unlocked : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await Task.Yield(); // Unlocks later, as a file lock does
    }
}
