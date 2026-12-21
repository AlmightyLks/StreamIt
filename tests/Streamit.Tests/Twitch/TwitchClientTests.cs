using System.Net;
using Shouldly;
using Streamit.Engine.Twitch;
using Streamit.Tests.Helpers;

namespace Streamit.Tests.Twitch;

[TestClass]
public sealed class TwitchClientTests
{
    private const string Token = "secret-access-token";
    private readonly FakeHttp _http = new();
    private TwitchClient Client => new(_http.Client(), "client-1");

    public TestContext TestContext { get; set; } = null!;
    private CancellationToken Ct => TestContext.CancellationToken;

    [TestMethod]
    public async Task StartDeviceSignInAsync_AsksForTheBroadcastScope_AndReadsTheCode()
    {
        _http.Answer(HttpStatusCode.OK, """
            {"device_code":"dev","expires_in":1800,"interval":5,"user_code":"ABCD1234","verification_uri":"https://www.twitch.tv/activate?public=true&device-code=ABCD1234"}
            """);

        var code = await Client.StartDeviceSignInAsync(Ct);

        code.ShouldBe(new DeviceCode("dev", "ABCD1234", new Uri("https://www.twitch.tv/activate?public=true&device-code=ABCD1234"),
            TimeSpan.FromSeconds(1800), TimeSpan.FromSeconds(5)));
        var request = _http.Requests.Single();
        request.Method.ShouldBe(HttpMethod.Post);
        request.Uri.ShouldBe(new Uri("https://id.twitch.tv/oauth2/device"));
        request.Body.ShouldBe("client_id=client-1&scopes=channel%3Amanage%3Abroadcast");
    }

    [TestMethod]
    public async Task PollDeviceSignInAsync_Pending_IsNull()
    {
        _http.Answer(HttpStatusCode.BadRequest, """{"status":400,"message":"authorization_pending"}""");

        (await Client.PollDeviceSignInAsync(Code, Ct)).ShouldBeNull();
        _http.Requests.Single().Body.ShouldBe(
            "client_id=client-1&scopes=channel%3Amanage%3Abroadcast&device_code=dev&grant_type=urn%3Aietf%3Aparams%3Aoauth%3Agrant-type%3Adevice_code");
    }

    [TestMethod]
    public async Task PollDeviceSignInAsync_Done_GivesTheTokens()
    {
        _http.Answer(HttpStatusCode.OK, """{"access_token":"a","expires_in":14400,"refresh_token":"r","scope":["channel:manage:broadcast"],"token_type":"bearer"}""");

        (await Client.PollDeviceSignInAsync(Code, Ct)).ShouldBe(new TwitchTokens("a", TimeSpan.FromSeconds(14400), "r"));
    }

    [TestMethod]
    public async Task PollDeviceSignInAsync_CodeExpired_IsRefused()
    {
        _http.Answer(HttpStatusCode.BadRequest, """{"status":400,"message":"invalid device code"}""");

        var e = await Should.ThrowAsync<TwitchException>(() => Client.PollDeviceSignInAsync(Code, Ct));
        e.Failure.ShouldBe(TwitchFailure.Refused);
    }

    [TestMethod]
    public async Task RefreshAsync_SendsNoSecret()
    {
        _http.Answer(HttpStatusCode.OK, """{"access_token":"a2","expires_in":14400,"refresh_token":"r2","scope":[],"token_type":"bearer"}""");

        (await Client.RefreshAsync("r1", Ct)).ShouldBe(new TwitchTokens("a2", TimeSpan.FromSeconds(14400), "r2"));
        var request = _http.Requests.Single();
        request.Uri.ShouldBe(new Uri("https://id.twitch.tv/oauth2/token"));
        request.Body.ShouldBe("client_id=client-1&grant_type=refresh_token&refresh_token=r1");
    }

    [TestMethod]
    public async Task RefreshAsync_InvalidRefreshToken_IsSignInInvalid()
    {
        _http.Answer(HttpStatusCode.BadRequest, """{"error":"Bad Request","status":400,"message":"Invalid refresh token"}""");

        var e = await Should.ThrowAsync<TwitchException>(() => Client.RefreshAsync("r1", Ct));
        e.Failure.ShouldBe(TwitchFailure.SignInInvalid);
    }

    [TestMethod]
    public async Task GetSignedInUserAsync_ReadsTheFirstUser()
    {
        _http.Answer(HttpStatusCode.OK, """{"data":[{"id":"141981764","login":"twitchdev","display_name":"TwitchDev"}]}""");

        (await Client.GetSignedInUserAsync(Token, Ct)).ShouldBe(("141981764", "twitchdev", "TwitchDev"));
        var request = _http.Requests.Single();
        request.Uri.ShouldBe(new Uri("https://api.twitch.tv/helix/users"));
        request.Headers["Client-Id"].ShouldBe("client-1");
        request.Headers["Authorization"].ShouldBe($"Bearer {Token}");
    }

    [TestMethod]
    public async Task SetChannelAsync_SendsTitleAndCategory()
    {
        _http.Answer(HttpStatusCode.NoContent);

        await Client.SetChannelAsync(Token, "1", "A", "9", Ct);

        var request = _http.Requests.Single();
        request.Method.ShouldBe(HttpMethod.Patch);
        request.Uri.ShouldBe(new Uri("https://api.twitch.tv/helix/channels?broadcaster_id=1"));
        request.Body.ShouldBe("""{"title":"A","game_id":"9"}""");
        request.Headers["Authorization"].ShouldBe($"Bearer {Token}");
    }

    [TestMethod]
    public async Task SetChannelAsync_NoCategory_LeavesItOut()
    {
        _http.Answer(HttpStatusCode.NoContent);

        await Client.SetChannelAsync(Token, "1", "A", null, Ct);

        _http.Requests.Single().Body.ShouldBe("""{"title":"A"}""");
    }

    [TestMethod]
    public async Task SetChannelAsync_Unauthorized_IsSignInInvalid()
    {
        _http.Answer(HttpStatusCode.Unauthorized, """{"error":"Unauthorized","status":401,"message":"Invalid OAuth token"}""");

        var e = await Should.ThrowAsync<TwitchException>(() => Client.SetChannelAsync(Token, "1", "A", null, Ct));
        e.Failure.ShouldBe(TwitchFailure.SignInInvalid);
        e.Message.ShouldNotContain(Token);
    }

    [TestMethod]
    public async Task SetChannelAsync_BadRequest_IsRefusedWithTwitchsReason()
    {
        _http.Answer(HttpStatusCode.BadRequest, """{"error":"Bad Request","status":400,"message":"Title exceeds the 140 character limit."}""");

        var e = await Should.ThrowAsync<TwitchException>(() => Client.SetChannelAsync(Token, "1", "A", null, Ct));
        e.Failure.ShouldBe(TwitchFailure.Refused);
        e.Message.ShouldContain("Title exceeds the 140 character limit.");
    }

    [TestMethod]
    public async Task SetChannelAsync_ServerError_IsUnreachable()
    {
        _http.Answer(HttpStatusCode.ServiceUnavailable);

        (await Should.ThrowAsync<TwitchException>(() => Client.SetChannelAsync(Token, "1", "A", null, Ct)))
            .Failure.ShouldBe(TwitchFailure.Unreachable);
    }

    [TestMethod]
    public async Task SetChannelAsync_NoNetwork_IsUnreachable()
    {
        _http.Answer(_ => throw new HttpRequestException($"No route to host, token {Token}"));

        var e = await Should.ThrowAsync<TwitchException>(() => Client.SetChannelAsync(Token, "1", "A", null, Ct));
        e.Failure.ShouldBe(TwitchFailure.Unreachable);
        e.Message.ShouldNotContain(Token);
    }

    [TestMethod]
    public async Task SearchCategoriesAsync_ReadsTheMatches()
    {
        _http.Answer(HttpStatusCode.OK, """{"data":[{"id":"33214","name":"Fortnite","box_art_url":"https://x/{width}x{height}.jpg"}],"pagination":{}}""");

        (await Client.SearchCategoriesAsync(Token, "fort nite", 5, Ct)).ShouldBe([new TwitchCategory("33214", "Fortnite")]);
        _http.Requests.Single().Uri.ShouldBe(new Uri("https://api.twitch.tv/helix/search/categories?query=fort%20nite&first=5"));
    }

    [TestMethod]
    public async Task FindCategoryAsync_FollowsPagesToAnExactMatch()
    {
        _http.Answer(HttpStatusCode.OK, """{"data":[{"id":"5","name":"Always On Top"}],"pagination":{"cursor":"next"}}""")
             .Answer(HttpStatusCode.OK, """{"data":[{"id":"499973","name":"Always On"}],"pagination":{}}""");

        (await Client.FindCategoryAsync(Token, "always on", Ct)).ShouldBe(new TwitchCategory("499973", "Always On"));
        _http.Requests[1].Uri.Query.ShouldContain("after=next");
    }

    [TestMethod]
    public async Task FindCategoryAsync_NoExactMatch_IsNull()
    {
        _http.Answer(HttpStatusCode.OK, """{"data":[{"id":"5","name":"Elden Ring Nightreign"}],"pagination":{}}""");

        (await Client.FindCategoryAsync(Token, "Elden", Ct)).ShouldBeNull();
    }

    [TestMethod]
    public async Task SetChannelAsync_RefusedWithoutAReason_GivesTheStatus()
    {
        _http.Answer(HttpStatusCode.BadRequest, "{}");

        (await Should.ThrowAsync<TwitchException>(() => Client.SetChannelAsync(Token, "1", "A", null, Ct)))
            .Message.ShouldBe("Twitch refused: Bad Request");
    }

    [TestMethod]
    public async Task SearchCategoriesAsync_AnswerThatIsNotJson_IsUnreachable()
    {
        _http.Answer(HttpStatusCode.OK, "<html>maintenance</html>");

        var e = await Should.ThrowAsync<TwitchException>(() => Client.SearchCategoriesAsync(Token, "fort", 5, Ct));
        e.Failure.ShouldBe(TwitchFailure.Unreachable);
        e.Message.ShouldBe("Twitch answered with something Streamit can't read.");
    }

    [TestMethod]
    public void ClientId_FromTheEnvironment_WinsOverTheBuiltInOne()
    {
        var before = Environment.GetEnvironmentVariable(TwitchClientId.EnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(TwitchClientId.EnvironmentVariable, " dev-client ");
            TwitchClientId.Current.ShouldBe("dev-client");

            Environment.SetEnvironmentVariable(TwitchClientId.EnvironmentVariable, null);
            TwitchClientId.Current.ShouldBe(TwitchClientId.BuiltIn is { Length: > 0 } builtIn ? builtIn : null);
        }
        finally
        {
            Environment.SetEnvironmentVariable(TwitchClientId.EnvironmentVariable, before);
        }
    }

    private static readonly DeviceCode Code = new("dev", "ABCD1234", new Uri("https://www.twitch.tv/activate"), TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(5));
}
