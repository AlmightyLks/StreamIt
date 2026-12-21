using System.Net;
using Shouldly;
using Streamit.Engine.Twitch;
using Streamit.Tests.Helpers;

namespace Streamit.Tests.Twitch;

[TestClass]
public sealed class TwitchAuthTests
{
    private readonly FakeHttp _http = new();
    private readonly MemorySignInStore _store = new();
    private readonly WallClock _clock = new();
    private readonly TwitchAuth _auth;

    public TwitchAuthTests() => _auth = new TwitchAuth(new TwitchClient(_http.Client(), "client-1"), _store, _clock);

    public TestContext TestContext { get; set; } = null!;
    private CancellationToken Ct => TestContext.CancellationToken;

    private TwitchSignIn SignedIn(string token, string refresh, TimeSpan expiresIn) =>
        new(token, _clock.Now + expiresIn, refresh, "1", "dev", "Dev");

    private static string Tokens(string access, string refresh) =>
        $$"""{"access_token":"{{access}}","expires_in":14400,"refresh_token":"{{refresh}}","scope":[],"token_type":"bearer"}""";

    [TestMethod]
    public async Task SignInAsync_PendingTwiceThenDone_SavesTheSignIn()
    {
        _http.Answer(HttpStatusCode.OK, """{"device_code":"dev","expires_in":1800,"interval":0,"user_code":"ABCD","verification_uri":"https://www.twitch.tv/activate"}""")
             .Answer(HttpStatusCode.BadRequest, """{"status":400,"message":"authorization_pending"}""")
             .Answer(HttpStatusCode.BadRequest, """{"status":400,"message":"authorization_pending"}""")
             .Answer(HttpStatusCode.OK, Tokens("a", "r"))
             .Answer(HttpStatusCode.OK, """{"data":[{"id":"7","login":"dev","display_name":"Dev"}]}""");
        var shown = new List<string>();
        var changed = 0;
        _auth.SignedInChanged += () => changed++;

        var signIn = await _auth.SignInAsync(code => shown.Add(code.UserCode), Ct);

        shown.ShouldBe(["ABCD"]);
        signIn.ShouldBe(new TwitchSignIn("a", _clock.Now.AddHours(4), "r", "7", "dev", "Dev"));
        _store.SignIn.ShouldBe(signIn);
        _auth.Current.ShouldBe(signIn);
        changed.ShouldBe(1);
    }

    [TestMethod]
    public async Task SignInAsync_CodeExpires_IsRefused()
    {
        _http.Answer(HttpStatusCode.OK, """{"device_code":"dev","expires_in":0,"interval":0,"user_code":"ABCD","verification_uri":"https://www.twitch.tv/activate"}""")
             .Answer(HttpStatusCode.BadRequest, """{"status":400,"message":"authorization_pending"}""");

        var e = await Should.ThrowAsync<TwitchException>(() => _auth.SignInAsync(_ => { }, Ct));

        e.Failure.ShouldBe(TwitchFailure.Refused);
        _store.SignIn.ShouldBeNull();
    }

    [TestMethod]
    public async Task GetAsync_SignedOut_IsNull() =>
        (await _auth.GetAsync(Ct)).ShouldBeNull();

    [TestMethod]
    public async Task GetAsync_TokenAboutToExpire_IsRenewedAndTheNewOneSaved()
    {
        _store.SignIn = SignedIn("a1", "r1", TimeSpan.FromMinutes(4));
        _http.Answer(HttpStatusCode.OK, Tokens("a2", "r2"));

        var signIn = (await _auth.GetAsync(Ct)).ShouldNotBeNull();

        signIn.AccessToken.ShouldBe("a2");
        _store.SignIn.ShouldNotBeNull().RefreshToken.ShouldBe("r2");
    }

    [TestMethod]
    public async Task GetAsync_CancelledOnceTwitchHasRenewed_StillKeepsTheNewRefreshToken()
    {
        // Twitch has used up r1 by the time it answers: losing r2 now would sign the user out later.
        _store.SignIn = SignedIn("a1", "r1", TimeSpan.FromMinutes(4));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _http.Answer(_ =>
        {
            stop.Cancel();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Tokens("a2", "r2")) });
        });

        try
        {
            await _auth.GetAsync(stop.Token);
        }
        catch (OperationCanceledException)
        {
        }

        _store.SignIn.ShouldNotBeNull().RefreshToken.ShouldBe("r2");
    }

    [TestMethod]
    public async Task GetAsync_TokenStillGood_SendsNothing()
    {
        _store.SignIn = SignedIn("a1", "r1", TimeSpan.FromHours(1));

        (await _auth.GetAsync(Ct)).ShouldBe(_store.SignIn);
        _http.Requests.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task CallAsync_Unauthorized_RenewsOnceAndTriesAgain()
    {
        _store.SignIn = SignedIn("a1", "r1", TimeSpan.FromHours(1));
        _http.Answer(HttpStatusCode.OK, Tokens("a2", "r2"));
        var tokens = new List<string>();

        var result = await _auth.CallAsync(signIn =>
        {
            tokens.Add(signIn.AccessToken);
            return tokens.Count is 1 ? throw new TwitchException(TwitchFailure.SignInInvalid, "no") : Task.FromResult(42);
        }, Ct);

        result.ShouldBe(42);
        tokens.ShouldBe(["a1", "a2"]);
        _http.Requests.Count.ShouldBe(1);
    }

    [TestMethod]
    public async Task CallAsync_RenewalRefused_SignsOut()
    {
        _store.SignIn = SignedIn("a1", "r1", TimeSpan.FromHours(1));
        _http.Answer(HttpStatusCode.BadRequest, """{"error":"Bad Request","status":400,"message":"Invalid refresh token"}""");
        var changed = 0;
        _auth.SignedInChanged += () => changed++;

        var e = await Should.ThrowAsync<TwitchException>(() =>
            _auth.CallAsync<int>(_ => throw new TwitchException(TwitchFailure.SignInInvalid, "no"), Ct));

        e.Failure.ShouldBe(TwitchFailure.SignInInvalid);
        _store.SignIn.ShouldBeNull();
        _auth.Current.ShouldBeNull();
        changed.ShouldBe(1);
    }

    [TestMethod]
    public async Task CallAsync_SignedOut_IsSignInInvalid() =>
        (await Should.ThrowAsync<TwitchException>(() => _auth.CallAsync(_ => Task.FromResult(1), Ct)))
            .Failure.ShouldBe(TwitchFailure.SignInInvalid);

    [TestMethod]
    public async Task CallAsync_AnotherProcessRenewedFirst_UsesItsSignIn()
    {
        _store.SignIn = SignedIn("a1", "r1", TimeSpan.FromHours(1));
        await _auth.GetAsync(Ct);
        _store.SignIn = SignedIn("b1", "r2", TimeSpan.FromHours(4)); // Renewed elsewhere: r1 is used up
        var tokens = new List<string>();

        await _auth.CallAsync(signIn =>
        {
            tokens.Add(signIn.AccessToken);
            return tokens.Count is 1 ? throw new TwitchException(TwitchFailure.SignInInvalid, "no") : Task.FromResult(0);
        }, Ct);

        tokens.ShouldBe(["a1", "b1"]);
        _http.Requests.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task GetAsync_SignedInElsewhereWhileSignedOut_IsPickedUp()
    {
        (await _auth.GetAsync(Ct)).ShouldBeNull();
        _store.SignIn = SignedIn("a1", "r1", TimeSpan.FromHours(1));

        (await _auth.GetAsync(Ct)).ShouldBe(_store.SignIn);
    }

    [TestMethod]
    public async Task SignOutAsync_ForgetsTheSignIn()
    {
        _store.SignIn = SignedIn("a1", "r1", TimeSpan.FromHours(1));
        await _auth.GetAsync(Ct);
        var changed = 0;
        _auth.SignedInChanged += () => changed++;

        await _auth.SignOutAsync(Ct);

        _store.SignIn.ShouldBeNull();
        _auth.Current.ShouldBeNull();
        changed.ShouldBe(1);
    }

    [TestMethod]
    public async Task GetAsync_SignedOutElsewhereBeforeRenewing_IsSignedOutHereToo()
    {
        _store.SignIn = SignedIn("a1", "r1", TimeSpan.FromHours(1));
        await _auth.GetAsync(Ct);
        _store.SignIn = null;
        _clock.Now += TimeSpan.FromHours(1);

        (await _auth.GetAsync(Ct)).ShouldBeNull();
        _auth.Current.ShouldBeNull();
        _http.Requests.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task GetAsync_TwitchDownWhileRenewing_ThrowsAndKeepsTheSignIn()
    {
        _store.SignIn = SignedIn("a1", "r1", TimeSpan.FromMinutes(4));
        _http.Answer(HttpStatusCode.ServiceUnavailable);

        (await Should.ThrowAsync<TwitchException>(() => _auth.GetAsync(Ct))).Failure.ShouldBe(TwitchFailure.Unreachable);
        _store.SignIn.ShouldNotBeNull().RefreshToken.ShouldBe("r1");
    }

    [TestMethod]
    public void Tokens_NeverShowThemselvesInText() =>
        new TwitchTokens("secret-a", TimeSpan.FromHours(1), "secret-r").ToString().ShouldBe("TwitchTokens");

    [TestMethod]
    public void SignIn_JsonRoundTrip_KeepsEverything()
    {
        var signIn = SignedIn("a1", "r1", TimeSpan.FromHours(1));

        TwitchSignIn.FromJson(signIn.ToJson()).ShouldBe(signIn);
        TwitchSignIn.FromJson("not json").ShouldBeNull();
        signIn.ToString().ShouldNotContain("a1");
    }
}
