using Shouldly;
using StreamIt.Engine.Sources;
using StreamIt.Tests.Helpers;

namespace StreamIt.Tests.Sources;

[TestClass]
public sealed class MultiSourceTests
{
    [TestMethod]
    public async Task GetNextVideoAsync_PlaysEachSourceToItsEnd_PassingOverEmptyOnes()
    {
        var source = new MultiSource([Queue("a1", "a2"), Queue(), Queue("c1")]);

        (await source.GetNextVideoAsync()).ShouldBe("a1");
        (await source.GetNextVideoAsync("a1")).ShouldBe("a2");
        (await source.GetNextVideoAsync("a2")).ShouldBe("c1");
        (await source.GetNextVideoAsync("c1")).ShouldBeNull();
        (await source.GetNextVideoAsync()).ShouldBe("a1");
    }

    [TestMethod]
    public async Task GetNextVideoAsync_HonoursEachSourcesExclusions_AndItsOwn()
    {
        var first = Queue("a1", "a2");
        first.Exclude("a1");
        var source = new MultiSource([first, Queue("b1", "b2")]);
        source.Exclude("b1");

        (await source.GetNextVideoAsync()).ShouldBe("a2");
        (await source.GetNextVideoAsync("a2")).ShouldBe("b2");
    }

    [TestMethod]
    public async Task GetNextVideoAsync_AskedAgain_GivesTheSameAnswer()
    {
        // The stream asks ahead for the next video while one plays, then asks again when it ends.
        var source = new MultiSource([Queue("a1"), Queue("b1", "b2")]);

        (await source.GetNextVideoAsync()).ShouldBe("a1");
        (await source.GetNextVideoAsync("a1")).ShouldBe("b1");
        (await source.GetNextVideoAsync("a1")).ShouldBe("b1");
        (await source.GetNextVideoAsync("b1")).ShouldBe("b2");
        (await source.GetNextVideoAsync("b2")).ShouldBeNull();
        (await source.GetNextVideoAsync()).ShouldBe("a1");
        (await source.GetNextVideoAsync("b2")).ShouldBeNull();
    }

    [TestMethod]
    public async Task GetNextVideoAsync_NoSources_HasNothing() =>
        (await new MultiSource([]).GetNextVideoAsync()).ShouldBeNull();

    [TestMethod]
    public void Dispose_StopsWatchingEveryFolder()
    {
        using var temp = new TempFolder();
        var folder = new FolderSource(temp.Path);
        folder.StartWatching();

        new MultiSource([folder, Queue()]).Dispose();

        folder.IsWatching.ShouldBeFalse();
    }

    private static Playlist Queue(params string[] videos)
    {
        var playlist = new Playlist();
        foreach (var video in videos)
            playlist.Add(video);
        return playlist;
    }
}
