using System.Text.Json;

namespace StreamIt.Engine.Twitch;

/// <summary>
/// Being signed in to Twitch: the tokens, and who they belong to.
/// </summary>
/// <param name="UserId">The user's id, which is the broadcaster id the channel is changed with.</param>
public sealed record TwitchSignIn(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    string RefreshToken,
    string UserId,
    string Login,
    string DisplayName)
{
    // Records print every property by default, which would show the tokens.
    public override string ToString() => $"{nameof(TwitchSignIn)} {{ Login = {Login} }}";

    /// <summary>The sign-in as JSON, as the stores keep it. It holds the tokens: keep it private.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, TwitchJsonContext.Default.TwitchSignIn);

    /// <summary>A sign-in kept as JSON, or null when the text isn't one.</summary>
    public static TwitchSignIn? FromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, TwitchJsonContext.Default.TwitchSignIn);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Tokens as Twitch hands them out.</summary>
public sealed record TwitchTokens(string AccessToken, TimeSpan ExpiresIn, string RefreshToken)
{
    public override string ToString() => nameof(TwitchTokens);
}

/// <summary>A code for signing in: shown to the user, who enters it at <paramref name="VerificationUri"/>.</summary>
/// <param name="Code">Twitch's device code, which StreamIt asks about; not shown.</param>
/// <param name="Interval">How long to wait between asking whether the user is done.</param>
public sealed record DeviceCode(string Code, string UserCode, Uri VerificationUri, TimeSpan ExpiresIn, TimeSpan Interval);
