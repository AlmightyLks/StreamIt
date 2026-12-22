namespace StreamIt.Engine.Twitch;

/// <summary>
/// Where the Twitch sign-in is kept: the system keychain for the desktop app, a private file for the CLI.
/// </summary>
public interface ITwitchSignInStore
{
    Task<TwitchSignIn?> LoadAsync(CancellationToken ct);
    Task SaveAsync(TwitchSignIn signIn, CancellationToken ct);
    Task DeleteAsync(CancellationToken ct);

    /// <summary>
    /// Keeps other processes sharing this store from renewing at the same time, which would use up
    /// the single-use refresh token twice. A store only one process uses can return at once.
    /// </summary>
    Task<IAsyncDisposable> LockAsync(CancellationToken ct);
}
