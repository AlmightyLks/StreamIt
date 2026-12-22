using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace StreamIt.Engine.Twitch;

/// <summary>
/// The few calls StreamIt makes to Twitch: signing in with a code, renewing the sign-in, finding
/// categories, and changing the channel's title and category. Failures come back as <see cref="TwitchException"/>.
/// </summary>
public sealed class TwitchClient(HttpClient http, string clientId)
{
    /// <summary>The one permission asked for: changing the channel's title and category.</summary>
    public const string Scope = "channel:manage:broadcast";

    private const string Auth = "https://id.twitch.tv/oauth2";
    private const string Helix = "https://api.twitch.tv/helix";

    /// <summary>The most categories Twitch lists at once.</summary>
    private const int PageSize = 100;

    /// <summary>How many pages <see cref="FindCategoryAsync"/> reads before giving up on an exact match.</summary>
    private const int MaxPages = 5;

    /// <summary>Starts signing in: gives the code the user enters on Twitch.</summary>
    public async Task<DeviceCode> StartDeviceSignInAsync(CancellationToken ct)
    {
        var answer = await PostFormAsync("device", [("client_id", clientId), ("scopes", Scope)], TwitchJsonContext.Default.DeviceAnswer, ct);
        return new DeviceCode(answer.DeviceCode, answer.UserCode, new Uri(answer.VerificationUri),
            TimeSpan.FromSeconds(answer.ExpiresIn), TimeSpan.FromSeconds(answer.Interval));
    }

    /// <summary>The tokens once the user has entered the code; null while they haven't yet.</summary>
    public async Task<TwitchTokens?> PollDeviceSignInAsync(DeviceCode code, CancellationToken ct)
    {
        try
        {
            return Tokens(await PostFormAsync("token", [
                ("client_id", clientId),
                ("scopes", Scope),
                ("device_code", code.Code),
                ("grant_type", "urn:ietf:params:oauth:grant-type:device_code"),
            ], TwitchJsonContext.Default.TokenAnswer, ct));
        }
        catch (TwitchException e) when (e.Message.EndsWith("authorization_pending", StringComparison.Ordinal))
        {
            return null;
        }
    }

    /// <summary>New tokens for a refresh token. A Public client needs no secret for this.</summary>
    public async Task<TwitchTokens> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        try
        {
            return Tokens(await PostFormAsync("token", [
                ("client_id", clientId),
                ("grant_type", "refresh_token"),
                ("refresh_token", refreshToken),
            ], TwitchJsonContext.Default.TokenAnswer, ct));
        }
        catch (TwitchException e) when (e.Failure is TwitchFailure.Refused)
        {
            // A refresh token that's used up, expired or revoked means signing in again.
            throw new TwitchException(TwitchFailure.SignInInvalid, e.Message);
        }
    }

    /// <summary>Who the access token belongs to.</summary>
    public async Task<(string Id, string Login, string DisplayName)> GetSignedInUserAsync(string accessToken, CancellationToken ct)
    {
        var page = await GetAsync($"{Helix}/users", accessToken, TwitchJsonContext.Default.PageUserData, ct);
        var user = page.Data.FirstOrDefault() ?? throw new TwitchException(TwitchFailure.SignInInvalid, "Twitch knows no user for this sign-in.");
        return (user.Id, user.Login, user.DisplayName);
    }

    /// <summary>Categories whose names start like the query, as Twitch's own search box finds them.</summary>
    public async Task<IReadOnlyList<TwitchCategory>> SearchCategoriesAsync(string accessToken, string query, int first, CancellationToken ct) =>
        (await SearchPageAsync(accessToken, query, first, after: null, ct)).Data.Select(Category).ToList();

    /// <summary>The category with exactly this name, case aside, or null when Twitch has none.</summary>
    public async Task<TwitchCategory?> FindCategoryAsync(string accessToken, string name, CancellationToken ct)
    {
        string? after = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var found = await SearchPageAsync(accessToken, name, PageSize, after, ct);
            if (found.Data.FirstOrDefault(category => string.Equals(category.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } match)
                return Category(match);
            if ((after = found.Pagination?.Cursor) is not { Length: > 0 })
                break;
        }

        return null;
    }

    /// <summary>Changes the channel's title and category; whichever is null stays as it is.</summary>
    public async Task SetChannelAsync(string accessToken, string broadcasterId, string? title, string? gameId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"{Helix}/channels?broadcaster_id={Uri.EscapeDataString(broadcasterId)}")
        {
            Content = JsonContent.Create(new ChannelChange(title, gameId), TwitchJsonContext.Default.ChannelChange),
        };
        using var response = await SendAsync(request, accessToken, ct);
    }

    private Task<Page<CategoryData>> SearchPageAsync(string accessToken, string query, int first, string? after, CancellationToken ct) =>
        GetAsync($"{Helix}/search/categories?query={Uri.EscapeDataString(query.Trim())}&first={first}"
            + (after is null ? "" : $"&after={Uri.EscapeDataString(after)}"),
            accessToken, TwitchJsonContext.Default.PageCategoryData, ct);

    private async Task<T> GetAsync<T>(string url, string accessToken, JsonTypeInfo<T> type, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await SendAsync(request, accessToken, ct);
        return await ReadAsync(response, type, ct);
    }

    private async Task<T> PostFormAsync<T>(string endpoint, (string Name, string Value)[] form, JsonTypeInfo<T> type, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Auth}/{endpoint}")
        {
            Content = new FormUrlEncodedContent(form.Select(field => KeyValuePair.Create(field.Name, field.Value))),
        };
        using var response = await SendAsync(request, accessToken: null, ct);
        return await ReadAsync(response, type, ct);
    }

    /// <summary>Sends a request, and turns every way it can fail into a <see cref="TwitchException"/>.</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string? accessToken, CancellationToken ct)
    {
        if (accessToken is not null)
        {
            request.Headers.Add("Client-Id", clientId);
            request.Headers.Authorization = new("Bearer", accessToken);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            // The exception's own message is left out: it isn't StreamIt's, so it can't be trusted to hold no token.
            throw new TwitchException(TwitchFailure.Unreachable, "Twitch could not be reached.");
        }

        if (response.IsSuccessStatusCode)
            return response;

        using (response)
        {
            var reason = await ReasonAsync(response, ct);
            throw response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => new TwitchException(TwitchFailure.SignInInvalid, $"Twitch no longer accepts the sign-in: {reason}"),
                >= HttpStatusCode.InternalServerError or HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout =>
                    new TwitchException(TwitchFailure.Unreachable, $"Twitch had a problem ({(int)response.StatusCode}): {reason}"),
                _ => new TwitchException(TwitchFailure.Refused, $"Twitch refused: {reason}"),
            };
        }
    }

    private static async Task<string> ReasonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var error = JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(ct), TwitchJsonContext.Default.ErrorAnswer);
            if (error?.Message is { Length: > 0 } message)
                return message;
        }
        catch (JsonException)
        {
        }

        return response.ReasonPhrase ?? ((int)response.StatusCode).ToString();
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync(type, ct)
                ?? throw new TwitchException(TwitchFailure.Unreachable, "Twitch answered with nothing.");
        }
        catch (JsonException)
        {
            throw new TwitchException(TwitchFailure.Unreachable, "Twitch answered with something StreamIt can't read.");
        }
    }

    private static TwitchTokens Tokens(TokenAnswer answer) =>
        new(answer.AccessToken, TimeSpan.FromSeconds(answer.ExpiresIn), answer.RefreshToken);

    private static TwitchCategory Category(CategoryData category) => new(category.Id, category.Name);
}
