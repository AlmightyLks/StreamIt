using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using StreamIt.Desktop.Services;

namespace StreamIt.Desktop.ViewModels;

/// <summary>A row of the recently played list: the video, how far it got, and when.</summary>
public sealed partial class PlayedItemViewModel(PlayedVideo played) : ObservableObject
{
    public string Name { get; } = VideoNames.Of(played.Video);

    /// <summary>How far it got and how long ago, like "12:34 in · 2 h ago".</summary>
    public string Detail { get; } = $"{LiveViewModel.FormatTime(played.Position)} in · {Ago(DateTimeOffset.Now - played.At)}";

    [ObservableProperty]
    private IImage? _thumbnail;

    public bool HasThumbnail => Thumbnail is not null;

    partial void OnThumbnailChanged(IImage? value) => OnPropertyChanged(nameof(HasThumbnail));

    /// <summary>Puts the video's picture beside it; none when it can't be had.</summary>
    public async Task LoadThumbnailAsync()
    {
        try
        {
            if (await Thumbnails.GetFileAsync(played.Video, CancellationToken.None) is not { } file)
                return;

            await using var stream = File.OpenRead(file);
            Thumbnail = Bitmap.DecodeToWidth(stream, 128);
        }
        catch (Exception)
        {
            // No picture is fine: the video may be gone.
        }
    }

    public static string Ago(TimeSpan since) => since switch
    {
        { TotalMinutes: < 1 } => "just now",
        { TotalHours: < 1 } => $"{(int)since.TotalMinutes} min ago",
        { TotalDays: < 1 } => $"{(int)since.TotalHours} h ago",
        { TotalDays: < 2 } => "yesterday",
        _ => $"{(int)since.TotalDays} days ago",
    };
}
