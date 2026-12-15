using CommunityToolkit.Mvvm.ComponentModel;
using Streamit.Engine.Sources;

namespace Streamit.Desktop.ViewModels;

/// <summary>
/// A folder of videos the playlist draws from. It can be ticked off without losing it, and it
/// remembers the videos left out of it. Saved between runs.
/// </summary>
public partial class SourceViewModel : ViewModelBase, IDisposable
{
    public SourceViewModel(string folder, bool isEnabled = true, IEnumerable<string>? excluded = null)
    {
        Source = new FolderSource(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
        foreach (var video in excluded ?? [])
            Source.Exclude(video);

        _isEnabled = isEnabled;
        Name = Path.GetFileName(Source.Path) is { Length: > 0 } name ? name : Source.Path;
    }

    /// <summary>The engine's view of the folder, which holds the exclusions and watches for new videos.</summary>
    public FolderSource Source { get; }

    public string Folder => Source.Path;

    /// <summary>The folder's own name.</summary>
    public string Name { get; }

    /// <summary>Whether its videos are in the playlist.</summary>
    [ObservableProperty]
    private bool _isEnabled;

    /// <summary>Every video in the folder, excluded ones too, as last listed.</summary>
    public IReadOnlyList<string> Videos { get; private set; } = [];

    /// <summary>How many videos it has and how many are left out, or that the folder is gone.</summary>
    [ObservableProperty]
    private string _summary = "";

    /// <summary>Lists the folder again; a folder that is gone has no videos.</summary>
    public async Task<IReadOnlyList<string>> RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            Videos = await Task.Run(() => Source.GetVideosAsync(cancellationToken).ToArrayAsync(cancellationToken).AsTask(), cancellationToken);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Videos = [];
        }

        UpdateSummary();
        return Videos;
    }

    public void UpdateSummary()
    {
        if (!Directory.Exists(Folder))
        {
            Summary = "Folder not found";
            return;
        }

        var excluded = Videos.Count(Source.Excluded.Contains);
        Summary = excluded is 0 ? Count(Videos.Count) : $"{Count(Videos.Count)} · {excluded} excluded";

        static string Count(int count) => count is 1 ? "1 video" : $"{count} videos";
    }

    /// <summary>Starts watching the folder; a folder that is gone is not watched.</summary>
    public void StartWatching(Action changed)
    {
        try
        {
            Source.Changed += changed;
            Source.StartWatching();
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Dispose() => Source.Dispose();
}
