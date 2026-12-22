namespace StreamIt.Engine.Twitch;

/// <summary>
/// Being signed in to Twitch: signing in with a code, and keeping the access token valid by renewing it.
/// </summary>
/// <param name="time">The clock; only tests give another.</param>
public sealed class TwitchAuth(TwitchClient client, ITwitchSignInStore store, TimeProvider? time = null)
{
    /// <summary>A token this close to expiring is renewed before it is used.</summary>
    private static readonly TimeSpan RenewBefore = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _renewing = new(1, 1);
    private TwitchSignIn? _current;
    private bool _loaded;

    /// <summary>How long a renewal, once asked for, is waited for even when the caller has given up.</summary>
    private static readonly TimeSpan RenewalTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The sign-in as last seen, or null when signed out.</summary>
    public TwitchSignIn? Current => Volatile.Read(ref _current);

    /// <summary>Raised when signing in or out, here or because Twitch no longer accepts the sign-in.</summary>
    public event Action? SignedInChanged;

    /// <summary>
    /// Signs in: <paramref name="show"/> gets the code to show the user, who enters it on Twitch; this
    /// waits until they have, then keeps the sign-in.
    /// </summary>
    /// <exception cref="TwitchException">The code expired, or Twitch couldn't be reached.</exception>
    public async Task<TwitchSignIn> SignInAsync(Action<DeviceCode> show, CancellationToken ct)
    {
        var code = await client.StartDeviceSignInAsync(ct);
        show(code);

        var expires = _time.GetUtcNow() + code.ExpiresIn;
        TwitchTokens? tokens;
        while ((tokens = await client.PollDeviceSignInAsync(code, ct)) is null)
        {
            if (_time.GetUtcNow() >= expires)
                throw new TwitchException(TwitchFailure.Refused, "The code expired before it was entered. Sign in again for a new one.");
            await Task.Delay(code.Interval, _time, ct);
        }

        var signIn = await SignInWithAsync(tokens, ct);
        await store.SaveAsync(signIn, ct);
        Set(signIn);
        return signIn;
    }

    /// <summary>Forgets the sign-in.</summary>
    public async Task SignOutAsync(CancellationToken ct)
    {
        await store.DeleteAsync(ct);
        Set(null);
    }

    /// <summary>
    /// The sign-in with an access token good for a while yet, renewed when needed, or null when signed
    /// out. While signed out the store is asked again each time, so a sign-in made elsewhere is picked up.
    /// </summary>
    /// <exception cref="TwitchException">Twitch couldn't be reached to renew it.</exception>
    public async Task<TwitchSignIn?> GetAsync(CancellationToken ct)
    {
        if (Current is null && await store.LoadAsync(ct) is { } stored)
        {
            // The first look at the store finds the sign-in there was all along; only later ones are news.
            if (_loaded)
                Set(stored);
            else
                Volatile.Write(ref _current, stored);
        }
        _loaded = true;

        return Current is { } signIn && signIn.ExpiresAt - _time.GetUtcNow() < RenewBefore
            ? await RenewAsync(signIn, ct)
            : Current;
    }

    /// <summary>
    /// Makes a call with the sign-in. When Twitch no longer takes the access token, it is renewed and
    /// the call made once more; when renewing is refused too, the sign-in is forgotten.
    /// </summary>
    /// <exception cref="TwitchException">Signed out, the sign-in was refused, or the call failed.</exception>
    public async Task<T> CallAsync<T>(Func<TwitchSignIn, Task<T>> call, CancellationToken ct)
    {
        var signIn = await GetAsync(ct) ?? throw NotSignedIn();
        try
        {
            return await call(signIn);
        }
        catch (TwitchException e) when (e.Failure is TwitchFailure.SignInInvalid)
        {
            return await call(await RenewAsync(signIn, ct) ?? throw NotSignedIn());
        }
    }

    /// <summary>
    /// A renewed sign-in in place of <paramref name="used"/>, or null when Twitch refused it and it
    /// was forgotten. If another process renewed it first, its sign-in is taken instead.
    /// </summary>
    private async Task<TwitchSignIn?> RenewAsync(TwitchSignIn used, CancellationToken ct)
    {
        await _renewing.WaitAsync(ct);
        TwitchSignIn? result;
        try
        {
            result = await RenewLockedAsync(used, ct);
        }
        finally
        {
            _renewing.Release();
        }
        return result;
    }

    private async Task<TwitchSignIn?> RenewLockedAsync(TwitchSignIn used, CancellationToken ct)
    {
        await using var locked = await store.LockAsync(ct);

        // The refresh token works once: whoever renewed first holds the only good one now.
        var stored = await store.LoadAsync(ct);
        if (stored is null)
        {
            Set(null);
            return null;
        }
        if (stored.RefreshToken != used.RefreshToken)
        {
            Set(stored);
            return stored;
        }

        // Once asked, Twitch uses up the old refresh token, so the new one is waited for and kept
        // even when the caller has moved on: dropping it would sign the user out at the next renewal.
        using var finish = new CancellationTokenSource(RenewalTimeout);
        TwitchTokens tokens;
        try
        {
            tokens = await client.RefreshAsync(used.RefreshToken, finish.Token);
        }
        catch (TwitchException e) when (e.Failure is TwitchFailure.SignInInvalid)
        {
            await store.DeleteAsync(finish.Token);
            Set(null);
            return null;
        }

        // Kept before it's used, so a crash right after can't lose the only good refresh token.
        var renewed = used with
        {
            AccessToken = tokens.AccessToken,
            RefreshToken = tokens.RefreshToken,
            ExpiresAt = _time.GetUtcNow() + tokens.ExpiresIn,
        };
        await store.SaveAsync(renewed, finish.Token);
        Set(renewed);
        return renewed;
    }

    private async Task<TwitchSignIn> SignInWithAsync(TwitchTokens tokens, CancellationToken ct)
    {
        var (id, login, displayName) = await client.GetSignedInUserAsync(tokens.AccessToken, ct);
        return new TwitchSignIn(tokens.AccessToken, _time.GetUtcNow() + tokens.ExpiresIn, tokens.RefreshToken, id, login, displayName);
    }

    private void Set(TwitchSignIn? signIn)
    {
        var before = Interlocked.Exchange(ref _current, signIn);

        // Renewing changes the tokens but not who is signed in.
        if ((before is null) != (signIn is null) || before?.UserId != signIn?.UserId)
            SignedInChanged?.Invoke();
    }

    private static TwitchException NotSignedIn() =>
        new(TwitchFailure.SignInInvalid, "Not signed in to Twitch.");
}
