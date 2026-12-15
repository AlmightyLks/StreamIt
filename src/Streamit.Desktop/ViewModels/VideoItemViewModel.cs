using CommunityToolkit.Mvvm.ComponentModel;

namespace Streamit.Desktop.ViewModels;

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

    public VideoItemViewModel(string path)
    {
        Path = path;
        Name = System.IO.Path.GetFileName(path);
    }

    public string Path { get; }

    /// <summary>The file's name, without its folder.</summary>
    public string Name { get; }

    [ObservableProperty]
    private PlayState _state = PlayState.Queued;

    [ObservableProperty]
    private bool _isOnAir;

    [ObservableProperty]
    private bool _isNext;

    /// <summary>What the video is doing, shown beside its name; empty while it just waits.</summary>
    public string StateText => State switch
    {
        PlayState.Converting => "Converting",
        PlayState.Ready => "Ready",
        PlayState.Failed => "Failed",
        _ => "",
    };
}
