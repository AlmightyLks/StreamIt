using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using CliWrap;
using CliWrap.Buffered;
using Shouldly;
using StreamIt.Engine;
using StreamIt.Engine.Destinations;
using StreamIt.Engine.Sources;
using StreamIt.Tests.Helpers;

namespace StreamIt.Tests;

/// <summary>
/// These tests stream for real with ffmpeg into a file, so they take a few seconds each.
/// </summary>
[TestClass]
[TestCategory("RequiresFfmpeg")]
public sealed class StreamingTests : IDisposable
{
    private static readonly TempFolder Clips = new();
    private static bool _hasFfmpeg;

    private readonly TempFolder _folder = new();
    private string Output => _folder.PathTo("out.ts");
    private string UnwritableOutput => Path.Combine(_folder.Path, "missing folder", "out.ts");

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static async Task CreateClips(TestContext context)
    {
        bool[] created = await Task.WhenAll(
            TestVideos.TryCreateAsync(Clips.PathTo("a.mp4"), 1.5, context.CancellationToken),
            TestVideos.TryCreateAsync(Clips.PathTo("b.mp4"), 1.5, context.CancellationToken));
        _hasFfmpeg = created.All(ok => ok);
    }

    [ClassCleanup]
    public static void DeleteClips() => Clips.Dispose();

    [TestInitialize]
    public void RequireFfmpeg()
    {
        if (!_hasFfmpeg)
            Assert.Inconclusive("ffmpeg is not installed.");
    }

    public void Dispose() => _folder.Dispose();

    [TestMethod]
    public async Task StartAsync_PlaysVideosBackToBackAndLoops()
    {
        var log = await StreamAsync(new FolderSource(Clips.Path), until: _ => OutputReachesAsync(4));

        var played = log.Where(line => line.StartsWith("Playing ")).ToList();
        played.Count.ShouldBeGreaterThanOrEqualTo(3);
        played[0].ShouldContain("a.mp4");
        played[1].ShouldContain("b.mp4");
        played[2].ShouldContain("a.mp4");

        var timestamps = await GetVideoTimestampsAsync(Output);
        timestamps.Length.ShouldBeGreaterThan(100);
        ShouldBeContinuous(timestamps);
    }

    [TestMethod]
    public async Task OnAirChanged_FollowsEachVideoOnce()
    {
        // Longer clips than the others: at test speed, a short one can go by between two progress reports.
        var clips = _folder.PathTo("clips");
        Directory.CreateDirectory(clips);
        await Task.WhenAll(
            TestVideos.TryCreateAsync(Path.Combine(clips, "a.mp4"), 2.5, TestContext.CancellationToken),
            TestVideos.TryCreateAsync(Path.Combine(clips, "b.mp4"), 2.5, TestContext.CancellationToken));
        var onAir = new ConcurrentQueue<string>();

        await StreamAsync(new FolderSource(clips), until: _ => Task.FromResult(onAir.Count >= 3),
            created: livestream => livestream.OnAirChanged += onAir.Enqueue);

        // Handlers run on a thread-pool thread, so their order is not guaranteed; what matters
        // is that both videos came on air and the stream looped back to the first.
        onAir.Select(Path.GetFileName).Take(3).Order(StringComparer.Ordinal).ShouldBe(["a.mp4", "a.mp4", "b.mp4"]);
    }

    [TestMethod]
    public async Task StartAsync_WithBitrate_ReencodesVideo()
    {
        await StreamAsync(new FolderSource(Clips.Path), until: _ => OutputReachesAsync(2.5), new() { VideoBitrateKbps = 300 });

        var timestamps = await GetVideoTimestampsAsync(Output);
        timestamps.Length.ShouldBeGreaterThan(60);
        ShouldBeContinuous(timestamps);
    }

    [TestMethod]
    public async Task StartAsync_WithVolume_TurnsTheSoundDown()
    {
        await StreamAsync(new FolderSource(Clips.Path), until: _ => OutputReachesAsync(2.5));
        var full = await MeanVolumeAsync(Output);
        File.Delete(Output);

        await StreamAsync(new FolderSource(Clips.Path), until: _ => OutputReachesAsync(2.5), new() { VolumePercent = 50 });
        var half = await MeanVolumeAsync(Output);

        // Half the amplitude is about 6 dB quieter.
        (full - half).ShouldBe(6, tolerance: 1);
    }

    /// <summary>The sound's mean volume in dB, as ffmpeg's volumedetect measures it.</summary>
    private async Task<double> MeanVolumeAsync(string file)
    {
        var result = await Cli.Wrap("ffmpeg")
            .WithArguments(["-hide_banner", "-nostdin", "-i", file, "-map", "0:a", "-af", "volumedetect", "-f", "null", "-"])
            .ExecuteBufferedAsync(TestContext.CancellationToken);
        var line = result.StandardError.Split('\n').First(line => line.Contains("mean_volume:"));
        return double.Parse(line[(line.IndexOf("mean_volume:") + 12)..].Replace("dB", "").Trim(), CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task StartAsync_ChangesToThePlaylist_PlayFromTheNextVideoOn()
    {
        var playlist = new Playlist();
        playlist.Add(Clips.PathTo("a.mp4"));

        var changed = false;
        var log = await StreamAsync(playlist, log =>
        {
            if (!changed && log.Any(line => line.StartsWith("Playing ") && line.Contains("a.mp4")))
            {
                playlist.Add(Clips.PathTo("b.mp4"));
                changed = true;
            }
            return Task.FromResult(changed && log.Any(line => line.StartsWith("Playing ") && line.Contains("b.mp4")));
        });

        changed.ShouldBeTrue();
        log.ShouldContain(line => line.StartsWith("Playing ") && line.Contains("b.mp4"));
        Restarts(log).ShouldBe([]);
    }

    [TestMethod]
    public async Task StartAsync_RemovingAQueuedVideoWhileLive_PlaysWhatIsLeft()
    {
        // A long video on air leaves the time to take the next one out of the queue while it plays.
        var onAir = _folder.PathTo("on-air.mp4");
        if (!await TestVideos.TryCreateAsync(onAir, 10, TestContext.CancellationToken))
            Assert.Inconclusive("ffmpeg is not installed.");

        var playlist = new Playlist();
        playlist.Add(onAir);
        playlist.Add(Clips.PathTo("b.mp4"));

        var removed = false;
        var log = await StreamAsync(playlist, log =>
        {
            if (!removed && log.Any(line => line.StartsWith("Playing ") && line.Contains("on-air.mp4")))
            {
                playlist.Remove(Clips.PathTo("b.mp4"));
                removed = true;
            }
            return Task.FromResult(removed && log.Count(line => line.StartsWith("Playing ") && line.Contains("on-air.mp4")) >= 2);
        });

        log.ShouldNotContain(line => line.StartsWith("Playing ") && line.Contains("b.mp4"));
        Restarts(log).ShouldBe([]);
    }

    [TestMethod]
    public async Task SkipAsync_EndsTheVideoOnAirAndPlaysTheNextOne()
    {
        // A long video on air leaves the time to skip it while it plays.
        var onAir = _folder.PathTo("on-air.mp4");
        if (!await TestVideos.TryCreateAsync(onAir, 10, TestContext.CancellationToken))
            Assert.Inconclusive("ffmpeg is not installed.");

        var playlist = new Playlist();
        playlist.Add(onAir);
        playlist.Add(Clips.PathTo("b.mp4"));

        var skipped = false;
        Livestream livestream = null!;
        var log = await StreamAsync(playlist, log =>
        {
            if (!skipped && log.Any(line => line.StartsWith("Playing ") && line.Contains("on-air.mp4")))
            {
                skipped = true;
                livestream.Skip();
            }
            return Task.FromResult(skipped && log.Any(line => line.StartsWith("Playing ") && line.Contains("b.mp4")));
        }, created: stream => livestream = stream);

        var next = Array.FindIndex(log, line => line.StartsWith("Playing ") && line.Contains("b.mp4"));
        (next > 0).ShouldBeTrue();
        log.ShouldContain(line => line.StartsWith("Skipped ") && line.Contains("on-air.mp4"));
        log[..next].Count(line => line.StartsWith("Playing ") && line.Contains("on-air.mp4"))
            .ShouldBe(1, "The skipped video must not come back before the next one plays");
        log[..next].ShouldNotContain(line => line.StartsWith("Feeder for "));
        log[next].ShouldContain(" at 00:00:0", customMessage: "The next video goes right after the part of the skipped one that was sent, not after all of it");
        Restarts(log).ShouldBe([], "Skipping must not reconnect the sender");
        ShouldBeContinuous(await GetVideoTimestampsAsync(Output));
    }

    [TestMethod]
    public async Task RequestRestart_RestartsQuickly()
    {
        var playlist = new Playlist();
        playlist.Add(Clips.PathTo("a.mp4"));

        Livestream livestream = null!;
        var restartRequestedAt = DateTimeOffset.MinValue;
        var resumedAt = DateTimeOffset.MinValue;

        var log = await StreamAsync(playlist, async log =>
        {
            // Once playing, request a restart.
            if (restartRequestedAt == DateTimeOffset.MinValue && log.Any(line => line.StartsWith("Playing ")))
            {
                restartRequestedAt = DateTimeOffset.Now;
                livestream.RequestRestart();
            }

            // Once playing again after the restart, record the time.
            if (restartRequestedAt != DateTimeOffset.MinValue && resumedAt == DateTimeOffset.MinValue
                && log.Count(line => line.StartsWith("Playing ")) >= 2)
            {
                resumedAt = DateTimeOffset.Now;
                return true;
            }

            return false;
        }, created: stream => livestream = stream);

        resumedAt.ShouldNotBe(DateTimeOffset.MinValue, "The stream should have resumed after the restart");
        var elapsed = resumedAt - restartRequestedAt;
        elapsed.TotalSeconds.ShouldBeLessThan(5, $"Restart took {elapsed.TotalSeconds:F1}s, expected under 5s");
        log.ShouldContain(line => line.Contains("Settings changed; restarting the sender"));
    }

    [TestMethod]
    public async Task PlannedRestartAfter_Reached_RestartsAndResumes()
    {
        var playlist = new Playlist();
        playlist.Add(Clips.PathTo("a.mp4"));

        var log = await StreamAsync(playlist, async log =>
        {
            // Wait until the planned restart has happened and playing has resumed.
            return log.Any(line => line.Contains("Planned restart")) && log.Count(line => line.StartsWith("Playing ")) >= 2;
        }, created: stream => stream.PlannedRestartAfter = TimeSpan.FromMilliseconds(500));

        log.ShouldContain(line => line.Contains("Planned restart"));
        Restarts(log).ShouldBeEmpty("A planned restart is not a failure, so no retry wait is logged");
    }

    [TestMethod]
    public async Task SetVolume_WhileStreaming_AppliesWithoutRestart()
    {
        var playlist = new Playlist();
        playlist.Add(Clips.PathTo("a.mp4"));

        Livestream livestream = null!;
        var volumeSet = false;

        var log = await StreamAsync(playlist, async log =>
        {
            if (!volumeSet && log.Any(line => line.StartsWith("Playing ")))
            {
                volumeSet = true;
                livestream.SetVolume(50);
            }

            // After setting volume, the stream should continue playing (no restart).
            return volumeSet && log.Count(line => line.StartsWith("Playing ")) >= 2;
        }, created: stream => livestream = stream);

        Restarts(log).ShouldBeEmpty("SetVolume should not restart the sender");
        log.ShouldNotContain(line => line.Contains("Settings changed; restarting the sender"));
    }

    [TestMethod]
    public async Task SetResolution_WhileStreaming_AppliesWithoutRestart()
    {
        var playlist = new Playlist();
        playlist.Add(Clips.PathTo("a.mp4"));

        Livestream livestream = null!;
        var resolutionSet = false;

        var log = await StreamAsync(playlist, async log =>
        {
            if (!resolutionSet && log.Any(line => line.StartsWith("Playing ")))
            {
                resolutionSet = true;
                livestream.SetResolution(new VideoSize(640, 360));
            }

            // After setting resolution, the stream should continue playing (no restart).
            return resolutionSet && log.Count(line => line.StartsWith("Playing ")) >= 2;
        }, created: stream => livestream = stream,
            settings: new LivestreamSettings { VideoBitrateKbps = 500, Resolution = new VideoSize(320, 240) });

        Restarts(log).ShouldBeEmpty("SetResolution should not restart the sender");
        log.ShouldNotContain(line => line.Contains("Settings changed; restarting the sender"));
    }

    [TestMethod]
    public async Task RequestRestart_ToRtmpServer_ReconnectsAndResumes()
    {
        var port = GetFreePort();
        var log = new ConcurrentQueue<string>();
        var first = _folder.PathTo("first.flv");
        var second = _folder.PathTo("second.flv");
        var destination = new RtmpDestination($"rtmp://127.0.0.1:{port}/live", "test-key");

        Livestream livestream = null!;
        var restartRequested = false;
        using var dropFirst = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var firstServer = StartRtmpServer(port, first, dropFirst.Token);
        Task? secondServer = null;
        using var stopSecond = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

        await RunAsync(new FolderSource(Clips.Path), destination: destination, log: log.Enqueue,
            created: stream => livestream = stream, until: async () =>
            {
                // Once playing, request a restart.
                if (!restartRequested && log.Any(line => line.StartsWith("Playing ")))
                {
                    restartRequested = true;
                    livestream.RequestRestart();
                }

                // After the restart, the old connection is dropped. Start a new server.
                if (restartRequested && secondServer is null)
                {
                    await dropFirst.CancelAsync();
                    await firstServer.ContinueWith(_ => { }, TaskScheduler.Default);
                    secondServer = StartRtmpServer(port, second, stopSecond.Token);
                }

                return secondServer is not null && await TestStream.HasStreamTimeAsync(second, 1, TestContext.CancellationToken);
            });
        await stopSecond.CancelAsync();
        await (secondServer ?? Task.CompletedTask).ContinueWith(_ => { }, TaskScheduler.Default);

        log.ShouldContain(line => line.Contains("Settings changed; restarting the sender"));
        var lines = log.ToArray();
        var restartIndex = Array.FindIndex(lines, line => line.Contains("Settings changed; restarting the sender"));
        lines.Skip(restartIndex + 1).ShouldContain(line => line.StartsWith("Playing "), "Playing should go on after the restart");
    }

    [TestMethod]
    public async Task NowPlaying_WhileStreaming_SaysWhatIsOnAir()
    {
        var playlist = new Playlist();
        playlist.Add(Clips.PathTo("a.mp4"));
        playlist.Add(Clips.PathTo("b.mp4"));

        Livestream livestream = null!;
        (string Video, TimeSpan Position)? playing = null;
        await StreamAsync(playlist, async _ =>
        {
            if (await TestStream.HasStreamTimeAsync(Output, 1, TestContext.CancellationToken))
                playing = livestream.NowPlaying;
            return playing is not null;
        }, created: stream => livestream = stream);

        playing.ShouldNotBeNull();
        playing.Value.Video.ShouldBeOneOf(Clips.PathTo("a.mp4"), Clips.PathTo("b.mp4"));
        playing.Value.Position.ShouldBeGreaterThanOrEqualTo(TimeSpan.Zero);
    }

    [TestMethod]
    public async Task StartAsync_YouTubeLinks_PlayFromTheLinksYtDlpGives()
    {
        // a is one file, b comes as picture and sound apart, c is gone from YouTube.
        var ytDlp = FakeYtDlp.Script(_folder, $"""
            case "$*" in
              *a0000000000*) echo '{Clips.PathTo("a.mp4")}' ;;
              *b0000000000*) echo '{Clips.PathTo("b.mp4")}'; echo '{Clips.PathTo("b.mp4")}' ;;
              *) echo "ERROR: Video unavailable" >&2; exit 1 ;;
            esac
            """);
        var playlist = new Playlist();
        foreach (var video in new[] { YouTubeLink('a'), YouTubeLink('b'), YouTubeLink('c'), Clips.PathTo("a.mp4") })
            playlist.Add(video);
        Livestream livestream = null!;

        var log = await StreamAsync(playlist, async log =>
        {
            _ = livestream.IsDownloadTooSlow;
            // The warning about the broken handler is logged on a background thread, so wait for it too.
            return await HasPlayed(log, "a.mp4")
                && log.Any(line => line.StartsWith("Something following the stream failed") && line.Contains("The handler broke."));
        }, created: stream =>
        {
            livestream = stream;
            stream.YtDlp = ytDlp;
            stream.OnAirChanged += _ => throw new InvalidOperationException("The handler broke.");
        });

        log.ShouldContain(line => line.StartsWith("Playing ") && line.Contains("a0000000000"));
        log.ShouldContain(line => line.StartsWith("Playing ") && line.Contains("b0000000000"));
        log.ShouldContain(line => line.StartsWith("Skipping ") && line.Contains("c0000000000") && line.Contains("ERROR: Video unavailable"));
        log.ShouldContain(line => line.StartsWith("Something following the stream failed") && line.Contains("The handler broke."));
    }

    [TestMethod]
    public async Task StartAsync_YouTubeLinkWithoutYtDlp_IsSkipped()
    {
        var playlist = new Playlist();
        playlist.Add(YouTubeLink('a'));
        playlist.Add(Clips.PathTo("a.mp4"));

        var log = await StreamAsync(playlist, log => HasPlayed(log, "a.mp4"));

        log.ShouldContain(line => line.StartsWith("Skipping ") && line.Contains("needs yt-dlp"));
    }

    [TestMethod]
    public async Task StartAsync_YouTubeLinkFollowedByAFile_PlaysBoth()
    {
        // The look-ahead gets the next video ready while one plays, but only for YouTube links:
        // a file is ready at once, so there is nothing to get ready after a link.
        var ytDlp = FakeYtDlp.Printing(_folder, Clips.PathTo("a.mp4"));
        var playlist = new Playlist();
        playlist.Add(YouTubeLink('a'));
        playlist.Add(Clips.PathTo("b.mp4"));

        var log = await StreamAsync(playlist, log => HasPlayed(log, "b.mp4"), created: stream => stream.YtDlp = ytDlp);

        log.ShouldContain(line => line.StartsWith("Playing ") && line.Contains("a0000000000"));
        log.ShouldContain(line => line.StartsWith("Playing ") && line.Contains("b.mp4"));
    }

    [TestMethod]
    public async Task GetTimelineAsync_AnInputThatCannotBeRead_IsNull()
    {
        var missing = _folder.PathTo("missing.mp4");

        (await Livestream.GetTimelineAsync([missing], TestContext.CancellationToken)).ShouldBeNull();
        (await Livestream.GetTimelineAsync([Clips.PathTo("a.mp4"), missing], TestContext.CancellationToken)).ShouldBeNull();
    }

    [TestMethod]
    public async Task MeasureReadSpeedAsync_FileOrYouTubeLink_IsFasterThanRealTime()
    {
        var ytDlp = FakeYtDlp.Printing(_folder, Clips.PathTo("a.mp4"));

        (await Livestream.MeasureReadSpeedAsync(Clips.PathTo("a.mp4"), null, TimeSpan.FromSeconds(3), TestContext.CancellationToken))
            .ShouldNotBeNull().ShouldBeGreaterThan(1);
        (await Livestream.MeasureReadSpeedAsync(YouTubeLink('a'), ytDlp, TimeSpan.FromSeconds(1), TestContext.CancellationToken))
            .ShouldNotBeNull().ShouldBeGreaterThan(1);
    }

    [TestMethod]
    public async Task MeasureReadSpeedAsync_NotAVideo_IsNull()
    {
        await File.WriteAllTextAsync(_folder.PathTo("text.mp4"), "not a video", TestContext.CancellationToken);

        (await Livestream.MeasureReadSpeedAsync(_folder.PathTo("text.mp4"), null, TimeSpan.FromSeconds(1), TestContext.CancellationToken)).ShouldBeNull();
    }

    [TestMethod]
    public async Task MeasureReadSpeedAsync_YouTubeLinkWithoutYtDlp_Throws() =>
        await Should.ThrowAsync<InvalidOperationException>(() =>
            Livestream.MeasureReadSpeedAsync(YouTubeLink('a'), null, TimeSpan.FromSeconds(1), TestContext.CancellationToken));

    private static string YouTubeLink(char id) => $"https://www.youtube.com/watch?v={new string(id, 1)}0000000000";

    [TestMethod]
    public async Task StartAsync_SkipsFilesThatAreNotVideos()    {
        await File.WriteAllTextAsync(_folder.PathTo("videos/a.mp4"), "not a video", TestContext.CancellationToken);
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("videos/b.mp4"));

        var log = await StreamAsync(new FolderSource(_folder.PathTo("videos")), until: log => HasPlayed(log, "b.mp4"));

        log.ShouldContain(line => line.StartsWith("Skipping ") && line.Contains("a.mp4"));
        log.ShouldContain(line => line.StartsWith("Playing ") && line.Contains("b.mp4"));
    }

    [TestMethod]
    public async Task StartAsync_UnchangedFormat_WarnsAboutEachProblemOnce()
    {
        await TestVideos.TryCreateAsync(_folder.PathTo("videos/big.mp4"), 1.5, TestContext.CancellationToken, size: "640x480");
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("videos/a.mp4"));

        // One pass over both videos is 3 s, so a little more covers a second play of the second video.
        var log = await StreamAsync(new FolderSource(_folder.PathTo("videos")), until: _ => OutputReachesAsync(3.2));

        log.Count(line => line.Contains("big.mp4") && line.Contains("differs from the first video's 320x240")).ShouldBe(1);
        log.ShouldNotContain(line => line.Contains("a.mp4") && line.Contains("differs"));
    }

    [TestMethod]
    public async Task StartAsync_NoVideos_LogsAndStops()
    {
        var log = await StreamAsync(new FolderSource(_folder.Path));

        log.ShouldContain("No playable videos found.");
    }

    [TestMethod]
    public async Task StartAsync_FeederFails_LogsAndContinues()
    {
        await TestVideos.CreateSubtitleOnlyAsync(_folder.PathTo("videos/a.mp4"), TestContext.CancellationToken);
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("videos/b.mp4"));

        var log = await StreamAsync(new FolderSource(_folder.PathTo("videos")), until: log => HasPlayed(log, "b.mp4"));

        log.ShouldContain(line => line.StartsWith("Feeder for ") && line.Contains("a.mp4") && line.Contains("exited with code"));
        log.ShouldContain(line => line.StartsWith("Playing ") && line.Contains("b.mp4"));
    }

    [TestMethod]
    public async Task StartAsync_SenderFails_RestartsWithFixedWaits()
    {
        var log = new ConcurrentQueue<string>();

        await RunAsync(new FolderSource(Clips.Path), output: UnwritableOutput, log: log.Enqueue,
            until: () => Task.FromResult(Restarts(log).Length >= 5));

        log.ShouldContain(line => line.StartsWith("Sender: ") && line.Contains("missing folder"));
        Restarts(log).ShouldAllBe(line => line.StartsWith("The sender ffmpeg exited with code "));
        Restarts(log).Take(5).Select(line => line[(line.IndexOf("Restarting in ", StringComparison.Ordinal) + 14)..line.IndexOf(" s", line.IndexOf("Restarting in ", StringComparison.Ordinal), StringComparison.Ordinal)])
            .ShouldBe(["0.05", "0.05", "0.05", "0.05", "0.05"], "Waits are fixed, not exponential");
    }

    [TestMethod]
    public async Task StartAsync_ResumePartWayIn_StartsAtTheKeyframeBeforeAndCarriesOn()
    {
        // The clips have a keyframe every second, so 1.2 s in starts at 1.0 s and leaves half a second.
        var log = await StreamAsync(new FolderSource(Clips.Path), _ => OutputReachesAsync(1.2),
            resume: new ResumePoint(Clips.PathTo("a.mp4"), TimeSpan.FromSeconds(1.2)));

        log[0].ShouldBe($"Playing {Clips.PathTo("a.mp4")} at 00:00:00, from 00:00:01.00");
        var a = await Media.GetFrameChecksumsAsync(Clips.PathTo("a.mp4"), TestContext.CancellationToken);
        var b = await Media.GetFrameChecksumsAsync(Clips.PathTo("b.mp4"), TestContext.CancellationToken);
        // The playlist loops on until the test stops it, further on a busy machine.
        var expected = a[30..].Concat(Enumerable.Range(0, 50).SelectMany(_ => b.Concat(a)));
        var received = await Media.GetFrameChecksumsAsync(Output, TestContext.CancellationToken);
        // The last few frames are left out: stopping the stream can cut them off mid-write.
        received[..^3].ShouldBe(expected.Take(received.Length - 3), "The stream should start at a.mp4's keyframe at 1 s, then go on with b.mp4");
        log.ShouldNotContain(line => line.Contains("Non-monotonic"), "The next video must not overlap the resumed one");
        ShouldBeContinuous(await GetVideoTimestampsAsync(Output));
    }

    [TestMethod]
    public async Task StartAsync_ResumeAtTheVeryEnd_GoesOnWithTheNextVideo()
    {
        var log = await StreamAsync(new FolderSource(Clips.Path), (log) => HasPlayed(log, "b.mp4"),
            resume: new ResumePoint(Clips.PathTo("a.mp4"), TimeSpan.FromSeconds(1.4)));

        log[0].ShouldStartWith($"Playing {Clips.PathTo("b.mp4")} at 00:00:00");
    }

    [TestMethod]
    public async Task StartAsync_ResumeAtTheEndOfTheLastVideo_LoopsToTheFirst()
    {
        var log = await StreamAsync(new FolderSource(Clips.Path), (log) => HasPlayed(log, "a.mp4"),
            resume: new ResumePoint(Clips.PathTo("b.mp4"), TimeSpan.FromSeconds(1.4)));

        log[0].ShouldStartWith($"Playing {Clips.PathTo("a.mp4")} at 00:00:00");
    }

    [TestMethod]
    public async Task StartAsync_ResumeVideoIsGone_StartsFromTheFirst()
    {
        var log = await StreamAsync(new FolderSource(Clips.Path), (log) => HasPlayed(log, "a.mp4"),
            resume: new ResumePoint(Clips.PathTo("gone.mp4"), TimeSpan.FromSeconds(1)));

        log[0].ShouldBe($"{Clips.PathTo("gone.mp4")} is gone; starting from the first video.");
        log[1].ShouldStartWith($"Playing {Clips.PathTo("a.mp4")} at 00:00:00");
    }

    [TestMethod]
    public async Task StartAsync_WithoutLog_HandlesEveryCase()
    {
        await File.WriteAllTextAsync(_folder.PathTo("videos/a.mp4"), "not a video", TestContext.CancellationToken);
        await TestVideos.CreateSubtitleOnlyAsync(_folder.PathTo("videos/b.mp4"), TestContext.CancellationToken);
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("videos/c.mp4"));
        var empty = Directory.CreateDirectory(_folder.PathTo("empty")).FullName;

        await RunAsync(new FolderSource(_folder.PathTo("videos")), until: () => OutputReachesAsync(0.5));
        await RunAsync(new FolderSource(empty));
        await RunAsync(new FolderSource(Clips.Path), output: UnwritableOutput, until: async () =>
        {
            await Task.Delay(100, TestContext.CancellationToken);
            return true;
        });
    }

    [TestMethod]
    public async Task StartAsync_CancelledBetweenLoops_StopsBeforeNextLoop()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var source = new CancelAfterOneLoopSource(Clips.PathTo("a.mp4"), cts);
        var livestream = new Livestream { Source = source, Destination = new FileDestination(Output), Settings = new() };

        await Should.ThrowAsync<OperationCanceledException>(() => livestream.StartAsync(cts.Token));

        source.Loops.ShouldBe(1);
    }

    [TestMethod]
    public async Task StartAsync_ToRtmpServer_DeliversVideoAndAudio()
    {
        var port = GetFreePort();
        var received = _folder.PathTo("received.flv");
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        giveUp.CancelAfter(TimeSpan.FromSeconds(30));

        // A local ffmpeg plays the RTMP server and saves what arrives.
        var server = Cli.Wrap("ffmpeg")
            .WithArguments([
                "-v", "error",                                      // Only log errors
                "-y",                                               // Overwrite the file if it exists
                "-listen", "1",                                     // Wait for one sender to connect
                "-i", $"rtmp://127.0.0.1:{port}/live/test-key",     // Address the sender streams to
                "-c", "copy",                                       // Save it unchanged
                "-flush_packets", "1",                              // Write each packet at once, so the test sees progress
                received,                                           // Output file
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(giveUp.Token);
        await Task.Delay(200, TestContext.CancellationToken);

        await RunAsync(new FolderSource(Clips.Path),
            until: () => TestStream.HasStreamTimeAsync(received, 2, TestContext.CancellationToken),
            destination: new RtmpDestination($"rtmp://127.0.0.1:{port}/live", "test-key"));
        await server;

        var result = await Cli.Wrap("ffprobe")
            .WithArguments([
                "-v", "error",                                      // Only log errors
                "-show_entries", "stream=codec_name",               // Print each stream's codec
                "-of", "default=noprint_wrappers=1:nokey=1",        // One bare name per line
                received,                                           // File to inspect
            ])
            .ExecuteBufferedAsync(TestContext.CancellationToken);
        result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ShouldBe(["h264", "aac"], ignoreOrder: true);
        (await GetVideoTimestampsAsync(received)).Length.ShouldBeGreaterThan(60);
    }

    [TestMethod]
    public async Task StartAsync_RtmpServerUnreachable_HidesStreamKey()
    {
        var log = new ConcurrentQueue<string>();
        var destination = new RtmpDestination($"rtmp://127.0.0.1:{GetFreePort()}/live", "secret-key");

        await RunAsync(new FolderSource(Clips.Path), destination: destination, log: log.Enqueue,
            until: () => Task.FromResult(Restarts(log).Length >= 1));

        log.ShouldContain(line => line.StartsWith("Sender: ") && line.Contains("/live/****"));
        log.ShouldNotContain(line => line.Contains("secret-key"));
    }

    [TestMethod]
    public async Task StartAsync_ServerDropsAndComesBack_ReconnectsAndResumes()
    {
        var port = GetFreePort();
        var log = new ConcurrentQueue<string>();
        var first = _folder.PathTo("first.flv");
        var second = _folder.PathTo("second.flv");
        var destination = new RtmpDestination($"rtmp://127.0.0.1:{port}/live", "test-key");

        using var dropFirst = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var firstServer = StartRtmpServer(port, first, dropFirst.Token);
        Task? secondServer = null;
        using var stopSecond = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

        await RunAsync(new FolderSource(Clips.Path), destination: destination, log: log.Enqueue, until: async () =>
        {
            // Once the first server has 2 seconds, it goes away and a new one takes its place.
            if (secondServer is null && await TestStream.HasStreamTimeAsync(first, 2, TestContext.CancellationToken))
            {
                await dropFirst.CancelAsync();
                await firstServer.ContinueWith(_ => { }, TaskScheduler.Default);
                secondServer = StartRtmpServer(port, second, stopSecond.Token);
            }

            return secondServer is not null && await TestStream.HasStreamTimeAsync(second, 1, TestContext.CancellationToken);
        });
        await stopSecond.CancelAsync();
        await (secondServer ?? Task.CompletedTask).ContinueWith(_ => { }, TaskScheduler.Default);

        var restart = Restarts(log).ShouldHaveSingleItem();
        restart.ShouldContain("resuming ");
        var lines = log.ToArray();
        lines.Skip(Array.IndexOf(lines, restart) + 1).ShouldContain(line => line.StartsWith("Playing "), "Playing should go on after the restart");

        // What the new server got starts at a keyframe of one of the clips: a whole second of either.
        string[][] clips = [
            await Media.GetFrameChecksumsAsync(Clips.PathTo("a.mp4"), TestContext.CancellationToken),
            await Media.GetFrameChecksumsAsync(Clips.PathTo("b.mp4"), TestContext.CancellationToken)];
        var received = await Media.GetFrameChecksumsAsync(second, TestContext.CancellationToken);
        received.Length.ShouldBeGreaterThan(15);
        clips.SelectMany(clip => new[] { clip[0], clip[30] }).ShouldContain(received[0]);
    }

    [TestMethod]
    public async Task StartAsync_ServerNeverAnswers_RestartsAsStalled()
    {
        // A server that takes the connection but never answers, like a hung network.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var log = new ConcurrentQueue<string>();

        await RunAsync(new FolderSource(Clips.Path), log: log.Enqueue, stallTimeout: TimeSpan.FromSeconds(1),
            destination: new RtmpDestination($"rtmp://127.0.0.1:{port}/live", "test-key"),
            until: () => Task.FromResult(Restarts(log).Length >= 1));

        Restarts(log).ShouldHaveSingleItem().ShouldStartWith("The stream stalled: nothing was sent for 1 s. Restarting in 0.05 s");
    }

    private Task StartRtmpServer(int port, string received, CancellationToken ct) => Cli.Wrap("ffmpeg")
        .WithArguments([
            "-v", "error",                                      // Only log errors
            "-y",                                               // Overwrite the file if it exists
            "-listen", "1",                                     // Wait for one sender to connect
            "-i", $"rtmp://127.0.0.1:{port}/live/test-key",     // Address the sender streams to
            "-c", "copy",                                       // Save it unchanged
            "-flush_packets", "1",                              // Write each packet at once, so the test sees progress
            received,                                           // Output file
        ])
        .WithValidation(CommandResultValidation.None)
        .ExecuteAsync(ct);

    /// <summary>
    /// Streams into <see cref="Output"/> until <paramref name="until"/> holds for the log so far,
    /// or until the stream ends by itself, and returns what was logged.
    /// </summary>
    private async Task<string[]> StreamAsync(
        LivestreamSource source,
        Func<IReadOnlyCollection<string>, Task<bool>>? until = null,
        LivestreamSettings? settings = null,
        ResumePoint? resume = null,
        Action<Livestream>? created = null)
    {
        var log = new ConcurrentQueue<string>();
        await RunAsync(source, until is null ? null : () => until(log), settings, log: log.Enqueue, resume: resume, created: created);
        return [.. log];
    }

    private Task RunAsync(
        LivestreamSource source,
        Func<Task<bool>>? until = null,
        LivestreamSettings? settings = null,
        string? output = null,
        Action<string>? log = null,
        LivestreamDestination? destination = null,
        ResumePoint? resume = null,
        TimeSpan? stallTimeout = null,
        Action<Livestream>? created = null)
    {
        // Short waits between restarts keep the restart tests quick.
        var livestream = new Livestream
        {
            Source = source,
            Destination = destination ?? new FileDestination(output ?? Output),
            Settings = settings ?? new(),
            Log = log is null ? null : entry => log(entry.ToString()),
            ReadRate = TestStream.Rate,
            FirstRetryDelay = TimeSpan.FromMilliseconds(50),
            StallTimeout = stallTimeout ?? TimeSpan.FromSeconds(15),
        };
        created?.Invoke(livestream);

        return TestStream.RunUntilAsync(livestream, until, TestContext.CancellationToken, resume);
    }

    private static string[] Restarts(IEnumerable<string> log) => [.. log.Where(line => line.Contains(". Restarting in "))];

    private Task<bool> OutputReachesAsync(double seconds) =>
        TestStream.HasStreamTimeAsync(Output, seconds, TestContext.CancellationToken);

    private static Task<bool> HasPlayed(IReadOnlyCollection<string> log, string video) =>
        Task.FromResult(log.Any(line => line.StartsWith("Playing ") && line.Contains(video)));

    private Task<double[]> GetVideoTimestampsAsync(string path) =>
        Media.GetPacketTimesAsync(path, "v", TestContext.CancellationToken);

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void ShouldBeContinuous(double[] timestamps)
    {
        foreach (var (previous, next) in timestamps.Zip(timestamps.Skip(1)))
        {
            (next - previous).ShouldBeGreaterThan(0, $"Timestamp went backwards at {previous:F3}s");
            (next - previous).ShouldBeLessThan(0.1, $"Gap at {previous:F3}s");
        }
    }

    /// <summary>
    /// Yields one video, then cancels the stream once that pass through the playlist is over.
    /// </summary>
    private sealed class CancelAfterOneLoopSource(string video, CancellationTokenSource cancellation) : LivestreamSource
    {
        public int Loops { get; private set; }

        protected override async Task<string?> NextAsync(string? previous, CancellationToken cancellationToken)
        {
            if (previous is not null)
            {
                await cancellation.CancelAsync(); // The pass is over
                return null;
            }

            Loops++;
            return video;
        }
    }
}
