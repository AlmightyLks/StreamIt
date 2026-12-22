namespace StreamIt.Engine.Twitch;

public enum TwitchFailure
{
    /// <summary>The sign-in is no longer valid: the user has to sign in again.</summary>
    SignInInvalid,

    /// <summary>Twitch said no to the request itself, such as a title that is too long. Trying again won't help.</summary>
    Refused,

    /// <summary>Twitch couldn't be reached, or had a problem of its own. Trying again later may help.</summary>
    Unreachable,
}

/// <summary>A call to Twitch that didn't work. Its message never holds a token.</summary>
public sealed class TwitchException(TwitchFailure failure, string message) : Exception(message)
{
    public TwitchFailure Failure { get; } = failure;
}
