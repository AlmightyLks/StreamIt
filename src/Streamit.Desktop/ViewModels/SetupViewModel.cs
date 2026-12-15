using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Streamit.Desktop.Services;
using Streamit.Engine;
using Streamit.Engine.Sources;

namespace Streamit.Desktop.ViewModels;

/// <summary>Where the stream goes.</summary>
public enum StreamDestination
{
    Local,
    YouTube,
    Twitch,
}

/// <summary>
/// One video quality: the size, frame rate and bitrate every video is converted to, or the files'
/// own when they are sent unchanged.
/// </summary>
public sealed record QualityPreset(string Name, int? BitrateKbps, VideoSize? Size, int? FrameRate)
{
    public static IReadOnlyList<QualityPreset> All { get; } =
    [
        new("Match the videos (sent unchanged)", null, null, null),
        new("1080p60 at 6 Mbit/s", 6000, new VideoSize(1920, 1080), 60),
        new("1080p30 at 6 Mbit/s", 6000, new VideoSize(1920, 1080), 30),
        new("720p60 at 4.5 Mbit/s", 4500, new VideoSize(1280, 720), 60),
        new("720p30 at 3 Mbit/s", 3000, new VideoSize(1280, 720), 30),
    ];

    public override string ToString() => Name;
}

/// <summary>What to stream and where, set up before going live.</summary>
public partial class SetupViewModel : ViewModelBase
{
    private readonly Keychain _keychain;
    private CancellationTokenSource? _loading;
    private CancellationTokenSource? _savingKey;
    private CancellationTokenSource? _converting;

    public SetupViewModel(Keychain keychain, AppSettings? settings = null)
    {
        _keychain = keychain;
        KeychainProblem = keychain.Problem;
        Apply(settings);

        // The empty-state hint follows the list.
        Videos.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasVideos));
    }

    /// <summary>The last saved setup, restored so the app opens ready to go live again.</summary>
    private void Apply(AppSettings? settings)
    {
        if (settings is null)
            return;

        if (settings.Destination is { } destination && Enum.TryParse(destination, out StreamDestination parsed))
            Destination = parsed;
        if (settings.QualityIndex is { } index && (uint)index < (uint)QualityPreset.All.Count)
            Quality = QualityPreset.All[index];
        Shuffle = settings.Shuffle ?? Shuffle;
        ConvertAhead = settings.ConvertAhead ?? ConvertAhead;
        if (settings.Folder is { } folder && Directory.Exists(folder))
            _ = SetFolderAsync(folder);
    }

    /// <summary>What to save so the next run starts from this setup.</summary>
    public AppSettings Capture()
    {
        var quality = 0;
        for (var i = 0; i < QualityPreset.All.Count; i++)
            if (QualityPreset.All[i] == Quality)
            {
                quality = i;
                break;
            }

        return new AppSettings
        {
            Destination = Destination.ToString(),
            Folder = Folder.Length is 0 ? null : Folder,
            QualityIndex = quality,
            Shuffle = Shuffle,
            ConvertAhead = ConvertAhead,
        };
    }

    /// <summary>Whether any videos are queued, which the empty-state hint follows.</summary>
    public bool HasVideos => Videos.Count > 0;

    /// <summary>Everything needed to start the stream, raised once the setup is ready.</summary>
    public event EventHandler<GoLiveRequest>? GoLiveRequested;

    /// <summary>Asks the user something before going live; true to go on.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }

    /// <summary>The GPU's encoder, once detected; the CPU's x264 until then.</summary>
    public VideoEncoder Encoder { get; set; } = VideoEncoder.Software;

    [ObservableProperty]
    private StreamDestination _destination = StreamDestination.Local;

    [ObservableProperty]
    private string _streamKey = "";

    [ObservableProperty]
    private string _folder = "";

    [ObservableProperty]
    private QualityPreset _quality = QualityPreset.All[2];

    [ObservableProperty]
    private bool _shuffle;

    [ObservableProperty]
    private bool _convertAhead;

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>How far converting ahead has got, out of 100; negative while not converting.</summary>
    [ObservableProperty]
    private int _conversionProgress = -1;

    /// <summary>Whether videos are being converted ahead of time right now.</summary>
    public bool Converting => ConversionProgress >= 0;

    partial void OnConversionProgressChanged(int value) => OnPropertyChanged(nameof(Converting));

    [ObservableProperty]
    private string? _status;

    /// <summary>Why stream keys can't be saved for good, shown once under the key field.</summary>
    [ObservableProperty]
    private string? _keychainProblem;

    /// <summary>The videos to play, in order.</summary>
    public ObservableCollection<VideoItemViewModel> Videos { get; } = [];

    public IReadOnlyList<QualityPreset> Qualities => QualityPreset.All;

    public bool NeedsKey => Destination is not StreamDestination.Local;

    partial void OnDestinationChanged(StreamDestination value)
    {
        OnPropertyChanged(nameof(NeedsKey));
        _ = LoadKeyAsync();
    }

    partial void OnStreamKeyChanged(string value)
    {
        // Saved a moment after typing stops, so a closed app doesn't lose a key.
        _savingKey?.Cancel();
        var saving = new CancellationTokenSource();
        _savingKey = saving;
        _ = SaveKeyLaterAsync(saving.Token);
    }

    /// <summary>Shows one folder's videos in the playlist, replacing what was there.</summary>
    public async Task SetFolderAsync(string path)
    {
        if (!Directory.Exists(path))
            return;

        _loading?.Cancel();
        var loading = new CancellationTokenSource();
        _loading = loading;

        Folder = path;
        Videos.Clear();
        Status = null;

        try
        {
            await foreach (var video in new FolderSource(path).GetVideosAsync(loading.Token))
                Videos.Add(new VideoItemViewModel(video));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Adds dropped or picked videos to the end of the playlist.</summary>
    public void AddVideos(IEnumerable<string> paths)
    {
        foreach (var path in paths.Where(path => File.Exists(path) && FolderSource.VideoExtensions.Contains(Path.GetExtension(path).TrimStart('.'))))
        {
            Videos.Add(new VideoItemViewModel(path));
            if (Folder.Length is 0)
                Folder = Path.GetDirectoryName(path) ?? "";
        }
    }

    [RelayCommand]
    private void RemoveVideo(VideoItemViewModel video) => Videos.Remove(video);

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task GoLiveAsync(CancellationToken cancellationToken)
    {
        Status = null;
        if (Videos.Count is 0)
        {
            Status = "Choose a folder of videos, or drag some in.";
            return;
        }

        if (NeedsKey && string.IsNullOrWhiteSpace(StreamKey))
        {
            Status = $"Give your {Destination} stream key.";
            return;
        }

        if (Destination is StreamDestination.Twitch && Confirm is { } confirm
            && !await confirm("If this stream is a rerun, mark it as one in your Twitch dashboard once it is live."))
            return;

        _converting?.Cancel();
        var converting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _converting = converting;

        try
        {
            IReadOnlyList<string> videos = [.. Videos.Select(video => video.Path)];
            var settings = new LivestreamSettings
            {
                VideoBitrateKbps = Quality.BitrateKbps,
                Resolution = Quality.Size,
                FrameRate = Quality.FrameRate,
            };

            if (ConvertAhead)
            {
                if (Quality.BitrateKbps is not { } bitrate || Quality.Size is not { } size || Quality.FrameRate is not { } frameRate)
                {
                    Status = "Converting ahead needs a quality with a bitrate, like 1080p30 at 6 Mbit/s.";
                    return;
                }

                videos = await ConvertAheadAsync(bitrate, size, frameRate, converting.Token);
                if (videos.Count is 0)
                    return;
            }

            var playlist = new Playlist();
            foreach (var video in videos)
                playlist.Add(video);
            if (Shuffle)
                playlist.Shuffle();

            GoLiveRequested?.Invoke(this, new GoLiveRequest(playlist, settings, Destination, StreamKey.Trim()));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Status = e.Message;
        }
        finally
        {
            IsBusy = false;
            ConversionProgress = -1;
        }
    }

    /// <summary>
    /// Converts every video into the stream's format, showing progress in the playlist, and returns
    /// the converted copies. Videos that can't be converted are left out of the stream.
    /// </summary>
    private async Task<IReadOnlyList<string>> ConvertAheadAsync(int bitrateKbps, VideoSize size, int frameRate, CancellationToken cancellationToken)
    {
        IsBusy = true;
        var prepareFolder = PrepareFolder();
        if (StreamConfig.GetPrepareFolderProblem(Folder, prepareFolder) is { } problem)
        {
            Status = problem;
            return [];
        }

        Directory.CreateDirectory(prepareFolder);
        var profile = new ConversionProfile(size, frameRate, bitrateKbps) { Encoder = Encoder };
        var converted = new List<string>();
        var failed = 0;

        for (var i = 0; i < Videos.Count; i++)
        {
            var item = Videos[i];
            var output = Path.ChangeExtension(
                Path.Combine(prepareFolder, PreparedName(Folder, item.Path)), ".mp4");
            ConversionProgress = i * 100 / Videos.Count;

            try
            {
                item.State = VideoItemViewModel.PlayState.Converting;
                await VideoConvert.ConvertAsync(item.Path, output, profile, cancellationToken);
                item.State = VideoItemViewModel.PlayState.Ready;
                converted.Add(output);
            }
            catch (InvalidOperationException)
            {
                item.State = VideoItemViewModel.PlayState.Failed;
                failed++;
            }
        }

        ConversionProgress = 100;
        if (failed > 0)
            Status = $"{failed} of {Videos.Count} videos could not be converted; the stream leaves them out.";

        return converted;
    }

    /// <summary>Videos are converted into the user's data folder, where they survive restarts.</summary>
    private static string PrepareFolder() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "streamit", "prepared");

    /// <summary>Where one video's converted copy goes inside the prepare folder. Videos outside the
    /// folder, dropped in by hand, are converted under their own name.</summary>
    private static string PreparedName(string folder, string video)
    {
        var relative = Path.GetRelativePath(folder, video);
        return relative.StartsWith("..", StringComparison.Ordinal) ? Path.GetFileName(video) : relative;
    }

    private async Task LoadKeyAsync()
    {
        try
        {
            StreamKey = await _keychain.GetAsync(Destination.ToString()) ?? "";
        }
        catch (Exception)
        {
            // A key that can't be read is just left empty.
        }
    }

    private async Task SaveKeyLaterAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(500, cancellationToken);
            await _keychain.SetAsync(Destination.ToString(), StreamKey, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            // The key stays in the field even when it can't be saved.
        }
    }
}
