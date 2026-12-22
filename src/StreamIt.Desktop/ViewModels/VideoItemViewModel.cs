using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using StreamIt.Desktop.Services;

namespace StreamIt.Desktop.ViewModels;

/// <summary>One video in the playlist, and what it is doing.</summary>
public partial class VideoItemViewModel : ViewModelBase
{
    public enum PlayState
    {
        Queued,
        Converting,
        Ready,
        Failed,
    }

    public VideoItemViewModel(string path, SourceViewModel? source = null)
    {
        Path = path;
        Source = source;
        Name = VideoNames.Of(path);
    }

    public string Path { get; }

    /// <summary>The folder it comes from, or null for a video dropped in on its own.</summary>
    public SourceViewModel? Source { get; }

    /// <summary>The source's name, shown beside the video's.</summary>
    public string SourceName => Source?.Name ?? "Added by hand";

    /// <summary>The file's name without its folder, or a YouTube video's title.</summary>
    public string Name { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private PlayState _state = PlayState.Queued;

    [ObservableProperty]
    private bool _isOnAir;

    /// <summary>Its own Twitch category, shown in its row; null when it takes its source's.</summary>
    [ObservableProperty]
    private string? _twitchCategoryText;

    [ObservableProperty]
    private bool _isNext;

    /// <summary>The row's place in the list that shows it, from 1; stamped by the list's owner.</summary>
    [ObservableProperty]
    private int _number;

    /// <summary>How far into it the next stream picks up, when it starts with this video.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private TimeSpan? _resumeAt;

    [ObservableProperty]
    private IImage? _thumbnail;

    /// <summary>Whether a frame of the video is there to show.</summary>
    public bool HasThumbnail => Thumbnail is not null;

    partial void OnThumbnailChanged(IImage? value) => OnPropertyChanged(nameof(HasThumbnail));

    /// <summary>
    /// Puts a frame from the video beside its name, pulled out in the background. A video without a
    /// readable frame simply shows no picture. Loaded small, so a long playlist doesn't eat memory.
    /// </summary>
    public async Task LoadThumbnailAsync(CancellationToken cancellationToken)
    {
        try
        {
            var file = await Thumbnails.GetFileAsync(Path, cancellationToken);
            if (file is null)
                return;

            await using var stream = File.OpenRead(file);
            Thumbnail = Bitmap.DecodeToWidth(stream, 128);
        }
        catch (Exception)
        {
            // No picture is fine: the frame may be impossible to take, or the folder changed.
        }
    }

    /// <summary>What the video is doing, shown beside its name; empty while it just waits.</summary>
    public string StateText => State switch
    {
        PlayState.Converting => "Processing",
        PlayState.Ready => "Ready",
        PlayState.Failed => "Failed",
        _ when ResumeAt is { } at => $"Resumes at {LiveViewModel.FormatTime(at)}",
        _ => "",
    };
}
