using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using StreamIt.Engine;
using StreamIt.Engine.YouTube;
using StreamIt.Tests.Helpers;

namespace StreamIt.Tests.YouTube;

[TestClass]
public sealed class YouTubeTests
{
    [TestMethod]
    [DataRow("https://www.youtube.com/@NASA", true)]
    [DataRow("https://www.youtube.com/@NASA/videos", true)]
    [DataRow("https://www.youtube.com/channel/UC123", true)]
    [DataRow("https://www.youtube.com/playlist?list=PL123", false)]
    [DataRow("https://www.youtube.com/watch?v=abc&list=PL123", false)]
    [DataRow("https://www.youtube.com/watch?v=abc", false)]
    public void IsChannel_TellsChannelsFromPlaylistsAndVideos(string url, bool channel) =>
        YtDlp.IsChannel(url).ShouldBe(channel);

    [TestMethod]
    [DataRow("https://www.youtube.com/@NASA", YouTubeTabs.Videos, "https://www.youtube.com/@NASA/videos")]
    [DataRow("https://www.youtube.com/@NASA/", YouTubeTabs.Shorts, "https://www.youtube.com/@NASA/shorts")]
    [DataRow("https://www.youtube.com/@NASA", YouTubeTabs.Streams, "https://www.youtube.com/@NASA/streams")]
    [DataRow("https://www.youtube.com/@NASA/shorts", YouTubeTabs.Videos, "https://www.youtube.com/@NASA/shorts")]
    [DataRow("https://www.youtube.com/channel/UC123", YouTubeTabs.Videos, "https://www.youtube.com/channel/UC123/videos")]
    [DataRow("https://www.youtube.com/playlist?list=PL123", YouTubeTabs.Videos, "https://www.youtube.com/playlist?list=PL123")]
    public void ChannelTab_LinksToTheTabOfAChannelItself(string url, YouTubeTabs tab, string listed) =>
        YtDlp.ChannelTab(url, tab).ShouldBe(listed);

    [TestMethod]
    public async Task ListAsync_WithSeveralTabs_PlaysThemInTurn_AndSkipsATabTheChannelHasNot()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.PathTo("videos.json"), """
            {"title": "NASA - Videos", "channel": "NASA", "entries": [{"id": "video2xxxxx"}, {"id": "video1xxxxx"}]}
            """);
        File.WriteAllText(folder.PathTo("streams.json"), """
            {"title": "NASA - Live", "channel": "NASA", "entries": [
              {"id": "livenowxxxx", "live_status": "is_live"}, {"id": "stream1xxxx", "live_status": "was_live"}
            ]}
            """);
        var ytDlp = FakeYtDlp.Script(folder, $"""
            case "$*" in
              */videos) cat '{folder.PathTo("videos.json")}' ;;
              */streams) cat '{folder.PathTo("streams.json")}' ;;
              *) echo "ERROR: This channel does not have a shorts tab" >&2; exit 1 ;;
            esac
            """);

        var listing = await ytDlp.ListAsync("https://www.youtube.com/@NASA", YouTubeTabs.All);

        listing.Title.ShouldBe("NASA");
        listing.Videos.Select(video => video.Id).ShouldBe(["video1xxxxx", "video2xxxxx", "stream1xxxx"]);
        listing.Count(YouTubeTabs.Videos).ShouldBe(2);
        listing.Count(YouTubeTabs.Shorts).ShouldBe(0);
        listing.Count(YouTubeTabs.Streams).ShouldBe(1);
        listing.Only(YouTubeTabs.Streams).Videos.Select(video => video.Id).ShouldBe(["stream1xxxx"]);
    }

    [TestMethod]
    public async Task ListAsync_ReadsAChannelOldestFirst_LeavingOutLiveStreams()
    {
        using var folder = new TempFolder();
        var ytDlp = FakeYtDlp.Printing(folder, """
            {"_type": "playlist", "title": "NASA - Videos", "channel": "NASA", "entries": [
              {"id": "new00000000", "title": "Newest", "duration": 60, "timestamp": 1700000000},
              {"id": "live0000000", "title": "Live now", "live_status": "is_live"},
              {"id": "old00000000", "title": "Oldest", "duration": 120.5, "timestamp": 1600000000}
            ]}
            """);

        var listing = await ytDlp.ListAsync("https://www.youtube.com/@NASA");

        listing.Title.ShouldBe("NASA");
        listing.IsChannel.ShouldBeTrue();
        listing.Videos.Select(video => video.Title).ShouldBe(["Oldest", "Newest"]);
        listing.Videos[0].Duration.ShouldBe(TimeSpan.FromSeconds(120.5));
        listing.Videos[0].Url.ShouldBe("https://www.youtube.com/watch?v=old00000000");
    }

    [TestMethod]
    public async Task ListAsync_KeepsAPlaylistsOrder()
    {
        using var folder = new TempFolder();
        var ytDlp = FakeYtDlp.Printing(folder, """
            {"_type": "playlist", "title": "Lofi mix", "channel": "Someone", "entries": [
              {"id": "first000000", "title": "First"}, {"id": "second00000", "title": "Second"}
            ]}
            """);

        var listing = await ytDlp.ListAsync("https://www.youtube.com/playlist?list=PL123");

        listing.Title.ShouldBe("Lofi mix");
        listing.Videos.Select(video => video.Id).ShouldBe(["first000000", "second00000"]);
    }

    [TestMethod]
    public async Task ListAsync_WhenYtDlpFails_SaysWhy()
    {
        using var folder = new TempFolder();
        var ytDlp = FakeYtDlp.Printing(folder, "", error: "ERROR: [youtube] This channel does not exist.", exitCode: 1);

        var failure = await Should.ThrowAsync<InvalidOperationException>(() => ytDlp.ListAsync("https://www.youtube.com/@nobody"));

        failure.Message.ShouldBe("ERROR: [youtube] This channel does not exist.");
    }

    [TestMethod]
    public async Task YouTubeSource_PlaysTheListingsLinksInOrder_AndSkipsExcludedOnes()
    {
        using var folder = new TempFolder();
        var source = new YouTubeSource(FakeYtDlp.Printing(folder, """
            {"_type": "playlist", "title": "Mix", "entries": [{"id": "a0000000000"}, {"id": "b0000000000"}, {"id": "c0000000000"}]}
            """), "https://www.youtube.com/playlist?list=PL1");
        source.Exclude("https://www.youtube.com/watch?v=b0000000000");

        var first = await source.GetNextVideoAsync();
        var second = await source.GetNextVideoAsync(first);

        first.ShouldBe("https://www.youtube.com/watch?v=a0000000000");
        second.ShouldBe("https://www.youtube.com/watch?v=c0000000000");
        (await source.GetNextVideoAsync(second)).ShouldBeNull();
    }

    [TestMethod]
    public async Task GetStreamUrlsAsync_WaitsForALinkThatIsRefusedAtFirst()
    {
        using var folder = new TempFolder();
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var link = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/video";
        var asked = 0;
        var serving = Task.Run(async () =>
        {
            foreach (var status in new[] { "403 Forbidden", "403 Forbidden", "200 OK" })
            {
                using var client = await server.AcceptTcpClientAsync();
                await using var stream = client.GetStream();
                _ = await stream.ReadAsync(new byte[4096]);
                asked++;
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            }
        });

        var links = await FakeYtDlp.Printing(folder, link).GetStreamUrlsAsync("https://www.youtube.com/watch?v=a0000000000");

        links.ShouldBe([link]);
        asked.ShouldBe(3);
        await serving;
    }

    [TestMethod]
    public async Task Downloader_WithAutoUpdateOff_DownloadsWhatIsListed_AndReadsTheLinkOnlyWhenAsked()
    {
        using var folder = new TempFolder();
        var reads = folder.PathTo("reads");
        File.WriteAllText(reads, "");
        File.WriteAllText(folder.PathTo("list.json"), """
            {"title": "Mix", "entries": [{"id": "a0000000000"}, {"id": "b0000000000"}]}
            """);
        var ytDlp = FakeYtDlp.Script(folder, $"""
            case "$*" in
              *--flat-playlist*) echo read >> '{reads}'; cat '{folder.PathTo("list.json")}' ;;
              *) while [ "$1" != "--output" ]; do shift; done; echo video > "$(echo "$2" | sed 's/%(ext)s/mp4/')" ;;
            esac
            """);
        const string url = "https://www.youtube.com/playlist?list=PL1";
        var videos = folder.PathTo("videos");
        using var downloader = new YouTubeDownloader(ytDlp, url, videos)
        {
            AutoUpdate = false,
            Listing = new YouTubeListing(url, "Mix", IsChannel: false, [new("a0000000000", "a", null, null)]),
        };

        downloader.Start();
        await WaitForAsync("a0000000000");
        File.ReadAllLines(reads).ShouldBeEmpty();

        await downloader.RefreshAsync();
        await WaitForAsync("b0000000000");
        File.ReadAllLines(reads).Length.ShouldBe(1);

        async Task WaitForAsync(string id)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (YouTubeDownloader.FindDownloaded(videos, id) is null)
                await Task.Delay(20, timeout.Token);
        }
    }

    [TestMethod]
    public void FileName_OrdersAChannelByUploadDate_AndAPlaylistByPlace()
    {
        var video = new YouTubeVideo("dQw4w9WgXcQ", "A: title / with \"odd\" bits?", null, new DateTimeOffset(2024, 5, 1, 12, 0, 0, TimeSpan.Zero));

        YouTubeDownloader.FileName(new YouTubeListing("u", "t", IsChannel: true, [video]), 0, video)
            .ShouldBe("2024-05-01 A  title   with  odd  bits [dQw4w9WgXcQ].mp4");
        YouTubeDownloader.FileName(new YouTubeListing("u", "t", IsChannel: false, [video]), 11, video)
            .ShouldStartWith("0012 A  title");
    }

    [TestMethod]
    public void FindDownloaded_FindsAVideoByItsId_WhateverItsTitle()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.PathTo("2024-05-01 Old title [dQw4w9WgXcQ].mp4"), "");
        File.WriteAllText(folder.PathTo("2024-05-02 Other [aaaaaaaaaaa].mp4.download.mp4"), "");

        YouTubeDownloader.FindDownloaded(folder.Path, "dQw4w9WgXcQ").ShouldBe(folder.PathTo("2024-05-01 Old title [dQw4w9WgXcQ].mp4"));
        YouTubeDownloader.FindDownloaded(folder.Path, "aaaaaaaaaaa").ShouldBeNull();
    }

    [TestMethod]
    public void FolderFor_NamesTheFolderAfterTheChannelOrPlaylist_AndTellsLinksApart()
    {
        var channel = YouTubeDownloader.FolderFor("/data", "https://www.youtube.com/@NASA");
        var playlist = YouTubeDownloader.FolderFor("/data", "https://www.youtube.com/playlist?list=PL123");

        Path.GetFileName(channel).ShouldStartWith("@NASA-");
        Path.GetFileName(playlist).ShouldStartWith("PL123-");
        Path.GetFileName(YouTubeDownloader.FolderFor("/data", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")).ShouldStartWith("dQw4w9WgXcQ-");
        YouTubeDownloader.FolderFor("/data", "https://www.youtube.com/@NASA/videos").ShouldNotBe(channel);
    }

    [TestMethod]
    public void StreamingAdvice_SuggestsStreamingForManyOrLongVideos_OrAFullDisk()
    {
        YouTubeListing Listing(int count, double minutes) => new("u", "t", false,
            [.. Enumerable.Range(0, count).Select(i => new YouTubeVideo($"{i:D11}", "v", TimeSpan.FromMinutes(minutes), null))]);

        Listing(10, 10).StreamingAdvice().ShouldBeNull();
        Listing(YouTubeListing.StreamAboveCount + 1, 1).StreamingAdvice().ShouldNotBeNull();
        Listing(5, 180).StreamingAdvice().ShouldNotBeNull();
        Listing(10, 10).StreamingAdvice(freeBytes: 1_000_000).ShouldNotBeNull();
    }

    [TestMethod]
    public void TotalLength_CountsVideosOfUnknownLengthAsTheAverage()
    {
        var listing = new YouTubeListing("u", "t", false,
        [
            new("a0000000000", "a", TimeSpan.FromMinutes(10), null),
            new("b0000000000", "b", TimeSpan.FromMinutes(20), null),
            new("c0000000000", "c", null, null),
        ]);

        listing.TotalLength.ShouldBe(TimeSpan.FromMinutes(45));
    }

    [TestMethod]
    public void GetProblem_RejectsALinkThatIsntOne_AndStreamingWithAPrepareFolder()
    {
        new StreamConfig { YouTube = ["not a link"] }.GetProblem().ShouldNotBeNull();
        new StreamConfig { YouTube = ["https://www.youtube.com/@NASA"] }.GetProblem().ShouldBeNull();
        new StreamConfig { YouTube = ["https://www.youtube.com/@NASA"], YouTubeMode = YouTubeMode.Stream, PrepareFolder = "/tmp/p" }
            .GetProblem().ShouldNotBeNull();
    }

    [TestMethod]
    public void Over_TreatsFoldersAndYouTubeLinksAsOneChoice()
    {
        var file = new StreamConfig { Folder = "/videos", YouTube = ["https://www.youtube.com/@a"] };

        var merged = new StreamConfig { YouTube = ["https://www.youtube.com/@b"] }.Over(file);

        merged.AllFolders.ShouldBeEmpty();
        merged.YouTube.ShouldBe(["https://www.youtube.com/@b"]);
    }

    [TestMethod]
    public async Task YouTubeSource_GetVideosAsync_ReadsTheLinkTheFirstTime()
    {
        using var folder = new TempFolder();
        var source = new YouTubeSource(FakeYtDlp.Printing(folder, """{"title": "Mix", "entries": [{"id": "a0000000000"}]}"""), "https://www.youtube.com/playlist?list=PL1");

        (await source.GetVideosAsync()).ShouldBe(["https://www.youtube.com/watch?v=a0000000000"]);
    }

    [TestMethod]
    public async Task YouTubeSource_LinkUnreadableOnANewPass_KeepsPlayingWhatWasListed()
    {
        using var folder = new TempFolder();
        var source = new YouTubeSource(FakeYtDlp.Printing(folder, "", error: "ERROR: offline", exitCode: 1), "https://www.youtube.com/playlist?list=PL1")
        {
            Listing = new YouTubeListing("u", "Mix", IsChannel: false, [new("a0000000000", "a", null, null)]),
        };

        (await source.GetNextVideoAsync()).ShouldBe("https://www.youtube.com/watch?v=a0000000000");
    }

    [TestMethod]
    public async Task YouTubeSource_Watching_SaysWhenTheVideosChanged_AndRidesOutFailures()
    {
        using var folder = new TempFolder();
        var reads = folder.PathTo("reads");
        var list = folder.PathTo("list.json");
        var fail = folder.PathTo("fail");
        File.WriteAllText(reads, "");
        File.WriteAllText(list, """{"title": "Mix", "entries": [{"id": "a0000000000"}]}""");
        var time = new FakeTimeProvider();
        var source = new YouTubeSource(FakeYtDlp.Script(folder, $"""
            echo read >> '{reads}'
            if [ -e '{fail}' ]; then echo "ERROR: offline" >&2; exit 1; fi
            cat '{list}'
            """), "https://www.youtube.com/playlist?list=PL1", time: time)
        {
            Listing = new YouTubeListing("u", "Mix", IsChannel: false, [new("a0000000000", "a", null, null)]),
        };
        var changed = 0;
        source.Changed += () => Interlocked.Increment(ref changed);
        int Reads() => File.ReadAllLines(reads).Length;

        source.StartWatching();
        await AdvanceUntilAsync(() => Reads() >= 1);
        changed.ShouldBe(0);

        File.WriteAllText(list, """{"title": "Mix", "entries": [{"id": "a0000000000"}, {"id": "b0000000000"}]}""");
        await AdvanceUntilAsync(() => Volatile.Read(ref changed) == 1);

        File.WriteAllText(fail, "");
        var before = Reads();
        await AdvanceUntilAsync(() => Reads() >= before + 2);
        source.Listing!.Videos.Count.ShouldBe(2);

        source.AutoUpdate = false;
        await Task.Delay(100);
        before = Reads();
        for (var i = 0; i < 5; i++)
        {
            time.Advance(YouTubeDownloader.RefreshEvery);
            await Task.Delay(20);
        }
        Reads().ShouldBe(before);

        source.Dispose();
        await Task.Delay(100);

        async Task AdvanceUntilAsync(Func<bool> done)
        {
            for (var i = 0; i < 500 && !done(); i++)
            {
                time.Advance(YouTubeDownloader.RefreshEvery);
                await Task.Delay(10);
            }
            done().ShouldBeTrue();
        }
    }

    [TestMethod]
    public async Task Downloader_LinkUnreadable_SaysWhy()
    {
        using var folder = new TempFolder();
        var failed = new TaskCompletionSource<string>();
        using var downloader = new YouTubeDownloader(FakeYtDlp.Printing(folder, "", error: "ERROR: This playlist does not exist.", exitCode: 1),
            "https://www.youtube.com/playlist?list=PL1", folder.PathTo("videos"));
        downloader.Failed += message => failed.TrySetResult(message);

        downloader.Start();

        (await failed.Task.WaitAsync(TimeSpan.FromSeconds(10))).ShouldBe("ERROR: This playlist does not exist.");
    }

    [TestMethod]
    public async Task Downloader_VideoThatCannotBeDownloaded_IsPassedOver()
    {
        using var folder = new TempFolder();
        var failed = new TaskCompletionSource<string>();
        var videos = folder.PathTo("videos");
        using var downloader = new YouTubeDownloader(DownloadingYtDlp(folder, refuse: "a0000000000"), "https://www.youtube.com/playlist?list=PL1", videos)
        {
            AutoUpdate = false,
            Listing = new YouTubeListing("u", "Mix", IsChannel: false, [new("a0000000000", "Private", null, null), new("b0000000000", "b", null, null)]),
        };
        downloader.Failed += message => failed.TrySetResult(message);

        downloader.Start();

        (await failed.Task.WaitAsync(TimeSpan.FromSeconds(10))).ShouldBe("Private: ERROR: Private video");
        await WaitForAsync(() => YouTubeDownloader.FindDownloaded(videos, "b0000000000") is not null);
        await WaitForAsync(() => downloader.Missing == 0);
    }

    [TestMethod]
    public async Task Downloader_ListingReplacedWhileDownloading_FollowsTheNewOne()
    {
        using var folder = new TempFolder();
        var videos = folder.PathTo("videos");
        using var downloader = new YouTubeDownloader(DownloadingYtDlp(folder), "https://www.youtube.com/playlist?list=PL1", videos)
        {
            AutoUpdate = false,
            Listing = new YouTubeListing("u", "Mix", IsChannel: false, [new("a0000000000", "a", null, null), new("b0000000000", "b", null, null)]),
        };
        var downloaded = new TaskCompletionSource();
        downloader.Downloaded += _ =>
        {
            downloader.Listing = new YouTubeListing("u", "Mix", IsChannel: false, []);
            downloaded.TrySetResult();
        };

        downloader.Start();

        await downloaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(200);
        YouTubeDownloader.FindDownloaded(videos, "b0000000000").ShouldBeNull();
    }

    [TestMethod]
    public void FileName_ShortensALongTitle()
    {
        var video = new YouTubeVideo("dQw4w9WgXcQ", new string('x', 119) + " and more", null, null);

        YouTubeDownloader.FileName(new YouTubeListing("u", "t", IsChannel: false, [video]), 0, video)
            .ShouldBe($"0001 {new string('x', 119)} [dQw4w9WgXcQ].mp4");
    }

    [TestMethod]
    public async Task GetStreamUrlsAsync_NoLink_IsAnError()
    {
        if (OperatingSystem.IsWindows())
            Assert.Inconclusive("The stand-in yt-dlp is a shell script.");

        using var folder = new TempFolder();

        (await Should.ThrowAsync<InvalidOperationException>(() => FakeYtDlp.Printing(folder, "\n").GetStreamUrlsAsync("https://www.youtube.com/watch?v=a0000000000")))
            .Message.ShouldBe("yt-dlp gave no link for https://www.youtube.com/watch?v=a0000000000.");
    }

    [TestMethod]
    public async Task GetStreamUrlsAsync_LinkThatDoesNotAnswer_IsHandedOutAsItIs()
    {
        using var folder = new TempFolder();
        using var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var link = $"http://127.0.0.1:{((IPEndPoint)closed.LocalEndpoint).Port}/video";
        closed.Stop(); // Nothing listens there now, so the connection is refused

        (await FakeYtDlp.Printing(folder, link).GetStreamUrlsAsync("https://www.youtube.com/watch?v=a0000000000")).ShouldBe([link]);
    }

    [TestMethod]
    public async Task YtDlpThatIsNotThere_CannotBeStarted()
    {
        using var folder = new TempFolder();

        (await Should.ThrowAsync<InvalidOperationException>(() => new YtDlp(folder.PathTo("yt-dlp")).ListAsync("https://www.youtube.com/@NASA")))
            .Message.ShouldStartWith($"yt-dlp could not be started from {folder.PathTo("yt-dlp")}");
    }

    [TestMethod]
    public void Find_TakesTheGivenYtDlpOnlyWhenItIsThere()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.PathTo("yt-dlp"), "");

        YtDlp.Find(folder.PathTo("yt-dlp")).ShouldNotBeNull().Executable.ShouldBe(folder.PathTo("yt-dlp"));
        YtDlp.Find(folder.PathTo("missing")).ShouldBeNull();
        Should.NotThrow(() => YtDlp.Find());
    }

    [TestMethod]
    public void Video_ThumbnailIsYouTubesSmallPicture() =>
        new YouTubeVideo("dQw4w9WgXcQ", "t", null, null).ThumbnailUrl.ShouldBe("https://i.ytimg.com/vi/dQw4w9WgXcQ/mqdefault.jpg");

    [TestMethod]
    public void TotalLength_NoLengthKnown_IsZero() =>
        new YouTubeListing("u", "t", false, [new("a0000000000", "a", null, null)]).TotalLength.ShouldBe(TimeSpan.Zero);

    private static async Task WaitForAsync(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
            await Task.Delay(20);
        done().ShouldBeTrue();
    }

    /// <summary>A stand-in yt-dlp that downloads a tiny file for each video, refusing the one with id <paramref name="refuse"/>.</summary>
    private static YtDlp DownloadingYtDlp(TempFolder folder, string refuse = "none") => FakeYtDlp.Script(folder, $"""
        case "$*" in
          *{refuse}*) echo "ERROR: Private video" >&2; exit 1 ;;
          *) while [ "$1" != "--output" ]; do shift; done; echo video > "$(echo "$2" | sed 's/%(ext)s/mp4/')" ;;
        esac
        """);
}
