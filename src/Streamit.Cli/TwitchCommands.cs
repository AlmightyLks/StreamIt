using System.CommandLine;
using Streamit.Engine;
using Streamit.Engine.Twitch;

/// <summary>The twitch login and logout commands, which keep the sign-in the run command changes the channel with.</summary>
internal static class TwitchCommands
{
    /// <summary>Said when the channel can't be changed for want of a sign-in.</summary>
    public const string SignInHint = "Run streamit twitch login.";

    /// <summary>The sign-in every streamit process on this machine shares.</summary>
    public static TwitchSignInFile SignInFile => new(Path.Combine(ControlCommands.DataFolder, "twitch.json"));

    public static Command Create()
    {
        var login = new Command("login", "Sign in to Twitch with a code, so run can set the title and category for each video");
        login.SetAction(async (_, cancellationToken) =>
        {
            if (TwitchClientId.Current is not { } clientId)
            {
                Console.Error.WriteLine($"{TwitchClientId.Missing} Give one in {TwitchClientId.EnvironmentVariable}.");
                return 1;
            }

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            var auth = new TwitchAuth(new TwitchClient(http, clientId), SignInFile);
            try
            {
                var signIn = await auth.SignInAsync(
                    code => Console.WriteLine($"Go to {code.VerificationUri} and enter {code.UserCode}"), cancellationToken);
                Console.WriteLine($"Signed in to Twitch as {signIn.DisplayName}.");
                return 0;
            }
            catch (TwitchException e)
            {
                Console.Error.WriteLine(e.Message);
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Not signed in.");
            }
            return 1;
        });

        var logout = new Command("logout", "Forget the Twitch sign-in");
        logout.SetAction(async (_, cancellationToken) =>
        {
            await SignInFile.DeleteAsync(cancellationToken);
            Console.WriteLine("Signed out of Twitch.");
        });

        return new Command("twitch", "Sign in to Twitch, so the stream's title and category follow each video") { login, logout };
    }
}

/// <summary>
/// Keeps the Twitch channel's title and category following the stream, for the run command. Works in the
/// background: whatever Twitch does, the stream goes on.
/// </summary>
internal sealed class TwitchFollower : IAsyncDisposable
{
    private static readonly TimeSpan LookAgainAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    private readonly TwitchChannelUpdater _updater;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _work;
    private string? _problem;

    private TwitchFollower(HttpClient http, TwitchChannelUpdater updater, Func<TwitchFollower, CancellationToken, Task> work)
    {
        (_http, _updater) = (http, updater);
        _work = Task.Run(() => work(this, _stopping.Token));
    }

    /// <summary>What was last set on the channel, and what went wrong, if anything.</summary>
    public TwitchUpdate Last => _updater.Last with { Problem = _updater.Last.Problem ?? _problem };

    /// <summary>
    /// Starts following, or says why it can't and returns null.
    /// </summary>
    /// <param name="sources">The stream's folders and YouTube links; any other category key is a single video.</param>
    public static TwitchFollower? Start(TwitchConfig config, IReadOnlyCollection<string> sources,
        Func<string, bool, CancellationToken, Task<VideoInfo>> describe, Action<LogEntry> log)
    {
        if (TwitchClientId.Current is not { } clientId)
        {
            log(new LogEntry(LogSeverity.Warning, "Twitch: {Problem} The title and category stay as they are.", TwitchClientId.Missing));
            return null;
        }

        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var client = new TwitchClient(http, clientId);
        var auth = new TwitchAuth(client, TwitchCommands.SignInFile);

        // The title can be set at once; the categories join once Twitch has found them.
        var updater = new TwitchChannelUpdater(auth, client, new TwitchSettings(config.Title, null, config.YouTubeGames ?? true),
            describe, log, signInHint: TwitchCommands.SignInHint);

        return new TwitchFollower(http, updater, async (follower, ct) =>
        {
            var resolved = false;
            while (true)
            {
                var wait = LookAgainAfter;
                try
                {
                    if (!resolved)
                    {
                        var (categories, problems) = await config.ResolveAsync(auth, client, sources, ct);
                        foreach (var problem in problems)
                            log(new LogEntry(LogSeverity.Warning, "Twitch: {Problem}", problem));
                        follower._problem = problems.FirstOrDefault();
                        updater.SettingsChanged(config.ToSettings(categories));
                        resolved = true;
                    }
                    else if (auth.Current is null)
                    {
                        await auth.GetAsync(ct); // Picks up a sign-in made since, which brings the channel up to date
                    }
                }
                catch (TwitchException e) when (e.Failure is TwitchFailure.Unreachable)
                {
                    wait = RetryAfter;
                }
                catch (TwitchException e) when (e.Failure is TwitchFailure.SignInInvalid)
                {
                    // Said once at the start, then looked for again in a while; a sign-in made meanwhile is picked up.
                    if (follower._problem is null)
                    {
                        follower._problem = $"{TwitchChannelUpdater.NotSignedIn} {TwitchCommands.SignInHint}";
                        log(new LogEntry(LogSeverity.Warning, "Twitch: {Problem}", follower._problem));
                    }
                }
                catch (TwitchException e)
                {
                    log(new LogEntry(LogSeverity.Warning, "Twitch: {Problem}", e.Message));
                    follower._problem = e.Message;
                    resolved = true; // Asking again would only be refused again
                }

                await Task.Delay(wait, ct);
            }
        });
    }

    /// <summary>A video came on air.</summary>
    public void OnAir(string video) => _updater.OnAir(video);

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        try
        {
            await _work;
        }
        catch (OperationCanceledException)
        {
        }
        await _updater.DisposeAsync();
        _stopping.Dispose();
        _http.Dispose();
    }
}
