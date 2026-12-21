using Shouldly;
using Streamit.Engine.Sources;
using Streamit.Tests.Helpers;

namespace Streamit.Tests.Sources;

[TestClass]
public sealed class FolderSourceTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public TestContext TestContext { get; set; } = null!;

    public void Dispose() => _folder.Dispose();

    [TestMethod]
    public async Task GetVideosAsync_ReturnsMp4FilesInOrdinalOrder()
    {
        var b = CreateFile("b.mp4");
        var a = CreateFile("a.mp4");
        var upper = CreateFile("Z.mp4");

        (await ListVideosAsync()).ShouldBe([upper, a, b]);
    }

    [TestMethod]
    public async Task GetVideosAsync_IncludesSubfolders()
    {
        var top = CreateFile("top.mp4");
        var nested = CreateFile(Path.Combine("season 1", "episode.mp4"));

        (await ListVideosAsync()).ShouldBe([nested, top], ignoreOrder: true);
    }

    [TestMethod]
    public async Task GetVideosAsync_IncludesEveryVideoFormat()
    {
        string[] videos = [.. FolderSource.VideoExtensions.Select(extension => CreateFile($"video{extension}"))];

        (await ListVideosAsync()).ShouldBe(videos, ignoreOrder: true);
    }

    [TestMethod]
    [DataRow("clip.MKV")]
    [DataRow("clip.Mp4")]
    public async Task GetVideosAsync_IgnoresExtensionCase(string name)
    {
        var video = CreateFile(name);

        (await ListVideosAsync()).ShouldBe([video]);
    }

    [TestMethod]
    public async Task GetVideosAsync_IgnoresOtherFileTypes()
    {
        var video = CreateFile("video.mkv");
        CreateFile("notes.txt");
        CreateFile("cover.jpg");
        CreateFile("subtitles.srt");
        CreateFile("no extension");
        CreateFile("mp4");

        (await ListVideosAsync()).ShouldBe([video]);
    }

    [TestMethod]
    public async Task GetVideosAsync_EmptyFolder_ReturnsNothing() =>
        (await ListVideosAsync()).ShouldBeEmpty();

    [TestMethod]
    public async Task GetVideosAsync_MissingFolder_Throws() =>
        await Should.ThrowAsync<DirectoryNotFoundException>(async () =>
            await ListVideosAsync(Path.Combine(_folder.Path, "does-not-exist")));

    [TestMethod]
    public async Task GetVideosAsync_CancelledToken_Throws()
    {
        CreateFile("video.mp4");
        var token = new CancellationToken(canceled: true);

        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await new FolderSource(_folder.Path).GetVideosAsync(token).ToListAsync());
    }

    [TestMethod]
    public async Task GetVideosAsync_CancelledViaWithCancellation_Throws()
    {
        CreateFile("video.mp4");
        var token = new CancellationToken(canceled: true);

        await Should.ThrowAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in new FolderSource(_folder.Path).GetVideosAsync().WithCancellation(token))
            {
            }
        });
    }

    [TestMethod]
    public async Task GetVideosAsync_CallerStopsEarly_ReturnsFirstVideo()
    {
        var first = CreateFile("a.mp4");
        CreateFile("b.mp4");

        var received = await new FolderSource(_folder.Path).GetVideosAsync(TestContext.CancellationToken)
            .FirstAsync(TestContext.CancellationToken);

        received.ShouldBe(first);
    }

    [TestMethod]
    public void Path_IsTheFolderPassedIn() =>
        new FolderSource(_folder.Path).Path.ShouldBe(_folder.Path);

    [TestMethod]
    public async Task GetNextVideoAsync_WalksTheFolderInOrder_AndRestartsAtTheTop()
    {
        var a = CreateFile("a.mp4");
        var b = CreateFile("b.mp4");
        var source = new FolderSource(_folder.Path);

        (await source.GetNextVideoAsync()).ShouldBe(a);
        (await source.GetNextVideoAsync(a)).ShouldBe(b);
        (await source.GetNextVideoAsync(b)).ShouldBeNull();
        (await source.GetNextVideoAsync()).ShouldBe(a);
    }

    [TestMethod]
    public async Task GetNextVideoAsync_EmptyFolder_HasNothing()
    {
        Directory.CreateDirectory(_folder.PathTo("empty"));

        (await new FolderSource(_folder.PathTo("empty")).GetNextVideoAsync()).ShouldBeNull();
    }

    [TestMethod]
    public async Task GetNextVideoAsync_NewPass_PicksUpFilesAddedAndSkipsRemovedOnes()
    {
        var a = CreateFile("a.mp4");
        var source = new FolderSource(_folder.Path);
        (await source.GetNextVideoAsync()).ShouldBe(a);
        (await source.GetNextVideoAsync(a)).ShouldBeNull();

        var b = CreateFile("b.mp4");

        (await source.GetNextVideoAsync()).ShouldBe(a);
        (await source.GetNextVideoAsync(a)).ShouldBe(b);
    }

    [TestMethod]
    public async Task GetNextVideoAsync_MissingFolder_Throws()
    {
        await Should.ThrowAsync<DirectoryNotFoundException>(async () =>
            await new FolderSource(_folder.PathTo("none")).GetNextVideoAsync());
    }

    [TestMethod]
    public async Task GetNextVideoAsync_SkipsExcludedVideos_UntilTheyAreIncluded()
    {
        var a = CreateFile("a.mp4");
        var b = CreateFile("b.mp4");
        var c = CreateFile("c.mp4");
        var source = new FolderSource(_folder.Path);

        source.Exclude(b).ShouldBeTrue();
        source.Exclude(b).ShouldBeFalse();
        (await source.GetNextVideoAsync(a)).ShouldBe(c);
        (await ListVideosAsync()).ShouldBe([a, b, c], "Listing shows excluded videos too");

        source.Exclude(a);
        source.Exclude(c);
        (await source.GetNextVideoAsync()).ShouldBeNull("Everything is excluded");

        source.Include(b).ShouldBeTrue();
        source.Include(b).ShouldBeFalse();
        (await source.GetNextVideoAsync()).ShouldBe(b);
    }

    [TestMethod]
    public async Task GetNextVideoAsync_VideoDeletedWhileOnAir_GoesOnAfterWhereItStood()
    {
        var a = CreateFile("a.mp4");
        var b = CreateFile("b.mp4");
        var c = CreateFile("c.mp4");
        using var source = new FolderSource(_folder.Path);
        var changed = Watch(source);
        (await source.GetNextVideoAsync(a)).ShouldBe(b);

        File.Delete(b);
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);

        (await source.GetNextVideoAsync(b)).ShouldBe(c);
        (await source.GetNextVideoAsync(b)).ShouldBe(c, "Asked again, as a status request does");
    }

    [TestMethod]
    public async Task StartWatching_NewVideoAfterTheOneOnAir_PlaysThisPass()
    {
        var a = CreateFile("a.mp4");
        using var source = new FolderSource(_folder.Path);
        var changed = Watch(source);
        source.IsWatching.ShouldBeTrue();
        (await source.GetNextVideoAsync()).ShouldBe(a);

        var b = CreateFile("b.mp4");
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);

        (await source.GetNextVideoAsync(a)).ShouldBe(b);
    }

    [TestMethod]
    public async Task Dispose_StopsWatching()
    {
        var a = CreateFile("a.mp4");
        var source = new FolderSource(_folder.Path);
        source.StartWatching();
        source.StartWatching(); // Twice is fine
        (await source.GetNextVideoAsync()).ShouldBe(a);

        source.Dispose();
        source.IsWatching.ShouldBeFalse();
        CreateFile("b.mp4");

        (await source.GetNextVideoAsync(a)).ShouldBeNull("Without watching, a new video waits for the next pass");
    }

    // Starts watching with a short settle time, and completes once a change is seen.
    private static TaskCompletionSource Watch(FolderSource source)
    {
        FolderSource.SettleTime = TimeSpan.FromMilliseconds(100);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Changed += () => changed.TrySetResult();
        source.StartWatching();
        return changed;
    }

    private async Task<List<string>> ListVideosAsync(string? folder = null) =>
        await new FolderSource(folder ?? _folder.Path)
            .GetVideosAsync(TestContext.CancellationToken)
            .ToListAsync(TestContext.CancellationToken);

    private string CreateFile(string relativePath)
    {
        var path = _folder.PathTo(relativePath);
        File.WriteAllBytes(path, []);
        return path;
    }
}
