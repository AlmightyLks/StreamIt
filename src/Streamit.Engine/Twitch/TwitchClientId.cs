namespace Streamit.Engine.Twitch;

/// <summary>
/// Streamit's registration with Twitch. Its client ID is public: a Public client has no secret.
/// </summary>
public static class TwitchClientId
{
    /// <summary>Streamit's own client ID, built in; empty until the app is registered on dev.twitch.tv.</summary>
    public const string BuiltIn = "";

    /// <summary>Gives another client ID, such as one for development; it wins over the built-in one.</summary>
    public const string EnvironmentVariable = "STREAMIT_TWITCH_CLIENT_ID";

    /// <summary>What's said when there is no client ID, so Twitch can't be used.</summary>
    public const string Missing = "No Twitch client ID is built in.";

    /// <summary>The client ID to use, or null when there is none.</summary>
    public static string? Current =>
        Environment.GetEnvironmentVariable(EnvironmentVariable) is { Length: > 0 } id ? id.Trim()
        : BuiltIn.Length > 0 ? BuiltIn
        : null;
}
