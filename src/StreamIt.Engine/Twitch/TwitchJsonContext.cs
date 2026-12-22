using System.Text.Json.Serialization;

namespace StreamIt.Engine.Twitch;

// Twitch's requests and answers, as far as StreamIt reads them.

internal sealed record DeviceAnswer(string DeviceCode, int ExpiresIn, int Interval, string UserCode, string VerificationUri);
internal sealed record TokenAnswer(string AccessToken, int ExpiresIn, string RefreshToken);
internal sealed record ErrorAnswer(string? Message);
internal sealed record Page<T>(T[] Data, Pagination? Pagination);
internal sealed record Pagination(string? Cursor);
internal sealed record UserData(string Id, string Login, string DisplayName);
internal sealed record CategoryData(string Id, string Name);
internal sealed record ChannelChange(string? Title, string? GameId);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DeviceAnswer))]
[JsonSerializable(typeof(TokenAnswer))]
[JsonSerializable(typeof(ErrorAnswer))]
[JsonSerializable(typeof(Page<UserData>))]
[JsonSerializable(typeof(Page<CategoryData>))]
[JsonSerializable(typeof(ChannelChange))]
[JsonSerializable(typeof(TwitchSignIn))]
internal sealed partial class TwitchJsonContext : JsonSerializerContext;
