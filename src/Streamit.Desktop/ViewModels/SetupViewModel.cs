using System.Collections.ObjectModel;
using Avalonia.Threading;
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
/// A named quality that fills in the resolution, frame rate and bitrate fields at once, or marks
/// them as chosen by hand.
/// </summary>
public sealed record QualityPreset(string Name, bool Unchanged, VideoSize? Size, int? FrameRate, int? BitrateKbps)
{
    public static readonly QualityPreset UnchangedPreset = new("Match the videos (sent unchanged)", true, null, null, null);
    public static readonly QualityPreset CustomPreset = new("Custom", false, null, null, null);

    public static IReadOnlyList<QualityPreset> All { get; } =
    [
        UnchangedPreset,
        new("1080p60, 6000 kbit/s", false, new VideoSize(1920, 1080), 60, 6000),
        new("1080p30, 6000 kbit/s", false, new VideoSize(1920, 1080), 30, 6000),
        new("720p60, 4500 kbit/s", false, new VideoSize(1280, 720), 60, 4500),
        new("720p30, 3000 kbit/s", false, new VideoSize(1280, 720), 30, 3000),
        CustomPreset,
    ];

    public override string ToString() => Name;
}

/// <summary>One of the common resolutions, or the choice to type one by hand.</summary>
public sealed record ResolutionOption(string Name, VideoSize? Size)
{
    public static readonly ResolutionOption Custom = new("Custom…", null);

    public static IReadOnlyList<ResolutionOption> All { get; } =
    [
        new("1440p", new VideoSize(2560, 1440)),
        new("1080p", new VideoSize(1920, 1080)),
        new("720p", new VideoSize(1280, 720)),
        new("480p", new VideoSize(854, 480)),
        new("360p", new VideoSize(640, 360)),
        Custom,
    ];

    public override string ToString() => Size is { } size ? $"{Name} ({size})" : Name;
}

/// <summary>What to stream and where, set up before going live.</summary>
public partial class SetupViewModel : ViewModelBase
{
    private readonly Keychain _keychain;
    private CancellationTokenSource? _loading;
    private CancellationTokenSource? _savingKey;
    private CancellationTokenSource? _converting;
    private bool _applying;

    public SetupViewModel(Keychain keychain, AppSettings? settings = null)
    {
        _keychain = keychain;
        KeychainProblem = keychain.Problem;
        Apply(settings);

        // The empty-state hint follows the list.
        Videos.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasVideos));

        // A new frame in the cache changes what the folders take; follow it, a moment after the
        // last of a folder's frames lands.
        Thumbnails.CacheChanged += () => Dispatcher.UIThread.Post(DebounceStorageRefresh);

        _ = RefreshStorageAsync();
    }

    /// <summary>The last saved setup, restored so the app opens ready to go live again.</summary>
    private void Apply(AppSettings? settings)
    {
        if (settings is null)
            return;

        if (settings.Destination is { } destination && Enum.TryParse(destination, out StreamDestination parsed))
            Destination = parsed;

        // The custom preset is set first so the field changes below don't mark it custom again.
        if (settings.SendUnchanged is true)
            Preset = QualityPreset.UnchangedPreset;
        else
        {
            Preset = QualityPreset.CustomPreset;
            if (settings.Resolution is { } resolution)
            {
                if (resolution == "custom")
                    SelectedResolution = ResolutionOption.Custom;
                else if (VideoSize.TryParse(resolution, out var size))
                    SelectedResolution = ResolutionOption.All.FirstOrDefault(option => option.Size == size, ResolutionOption.Custom);
            }
            if (settings.CustomResolution is { } custom && VideoSize.TryParse(custom, out var customSize))
            {
                SelectedResolution = ResolutionOption.Custom;
                WidthText = customSize.Width.ToString();
                HeightText = customSize.Height.ToString();
            }
            if (settings.FrameRate is { } frameRate && FrameRates.Contains(frameRate))
                FrameRate = frameRate;
            if (settings.BitrateKbps is { } bitrate && bitrate > 0)
                BitrateText = bitrate.ToString();
        }

        Shuffle = settings.Shuffle ?? Shuffle;
        ConvertAhead = settings.ConvertAhead ?? ConvertAhead;
        if (settings.Folder is { } folder && Directory.Exists(folder))
            _ = SetFolderAsync(folder);
    }

    /// <summary>What to save so the next run starts from this setup.</summary>
    public AppSettings Capture()
    {
        var unchanged = Preset.Unchanged;
        string? resolution = null;
        string? customResolution = null;
        int? frameRate = null;
        int? bitrateKbps = null;
        if (!unchanged)
        {
            resolution = SelectedResolution.Size?.ToString() ?? "custom";
            if (SelectedResolution.Size is null
                && int.TryParse(WidthText, out var width) && int.TryParse(HeightText, out var height))
                customResolution = $"{width}x{height}";
            frameRate = FrameRate;
            bitrateKbps = int.TryParse(BitrateText, out var bitrate) && bitrate > 0 ? bitrate : null;
        }

        return new AppSettings
        {
            Destination = Destination.ToString(),
            Folder = Folder.Length is 0 ? null : Folder,
            SendUnchanged = unchanged,
            Resolution = resolution,
            CustomResolution = customResolution,
            FrameRate = frameRate,
            BitrateKbps = bitrateKbps,
            Shuffle = Shuffle,
            ConvertAhead = ConvertAhead,
        };
    }

    /// <summary>
    /// The chosen size, frame rate and bitrate every video is converted to, or null when the videos
    /// are sent unchanged. A problem with the numbers is returned as text.
    /// </summary>
    private (VideoSize Size, int FrameRate, int BitrateKbps)? QualityChoice(out string? problem)
    {
        problem = null;
        if (Preset.Unchanged)
            return null;

        VideoSize size;
        if (SelectedResolution.Size is { } known)
        {
            size = known;
        }
        else
        {
            if (!int.TryParse(WidthText, out var width) || !int.TryParse(HeightText, out var height)
                || width <= 0 || height <= 0 || width % 2 != 0 || height % 2 != 0)
            {
                problem = "Give a custom resolution as even whole numbers, like 1280 and 720.";
                return null;
            }
            size = new VideoSize(width, height);
        }

        if (!int.TryParse(BitrateText, out var bitrate) || bitrate <= 0)
        {
            problem = "Give a bitrate in kbit/s, like 6000.";
            return null;
        }

        return (size, FrameRate, bitrate);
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

    /// <summary>Whether the stream key is shown as text instead of dots.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyMaskChar))]
    private bool _showKey;

    /// <summary>What hides the key in the key field: dots, or nothing when it is revealed.</summary>
    public char KeyMaskChar => ShowKey ? '\0' : '•';

    /// <summary>Shows the key as text, or hides it again.</summary>
    [RelayCommand]
    private void ToggleKeyVisibility() => ShowKey = !ShowKey;

    [ObservableProperty]
    private string _folder = "";

    [ObservableProperty]
    private QualityPreset _preset = QualityPreset.All[2];

    [ObservableProperty]
    private ResolutionOption _selectedResolution = ResolutionOption.All[1];

    [ObservableProperty]
    private string _widthText = "1920";

    [ObservableProperty]
    private string _heightText = "1080";

    [ObservableProperty]
    private int _frameRate = 30;

    [ObservableProperty]
    private string _bitrateText = "6000";

    /// <summary>Whether the videos are sent as they are, leaving quality choices out.</summary>
    public bool Unchanged => Preset.Unchanged;

    /// <summary>Whether the resolution is typed by hand instead of picked from the list.</summary>
    public bool CustomResolution => SelectedResolution == ResolutionOption.Custom;

    public IReadOnlyList<QualityPreset> Presets => QualityPreset.All;

    public IReadOnlyList<ResolutionOption> Resolutions => ResolutionOption.All;

    public IReadOnlyList<int> FrameRates { get; } = [24, 25, 30, 48, 50, 60];

    partial void OnPresetChanged(QualityPreset value)
    {
        OnPropertyChanged(nameof(Unchanged));

        // A preset fills the fields in; the fields' own changes must not mark it custom again.
        _applying = true;
        if (value.Size is { } size)
        {
            SelectedResolution = ResolutionOption.All.FirstOrDefault(option => option.Size == size, ResolutionOption.Custom);
            WidthText = size.Width.ToString();
            HeightText = size.Height.ToString();
        }
        if (value.FrameRate is { } frameRate)
            FrameRate = frameRate;
        if (value.BitrateKbps is { } bitrate)
            BitrateText = bitrate.ToString();
        _applying = false;
    }

    /// <summary>Editing a field by hand leaves the named presets behind.</summary>
    private void MarkCustom()
    {
        if (_applying || Preset == QualityPreset.CustomPreset)
            return;
        Preset = QualityPreset.CustomPreset;
    }

    partial void OnSelectedResolutionChanged(ResolutionOption value)
    {
        OnPropertyChanged(nameof(CustomResolution));
        MarkCustom();
    }

    partial void OnWidthTextChanged(string value) => MarkCustom();

    partial void OnHeightTextChanged(string value) => MarkCustom();

    partial void OnFrameRateChanged(int value) => MarkCustom();

    partial void OnBitrateTextChanged(string value) => MarkCustom();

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

    /// <summary>What Streamit's own folders take on disk, like "Prepared videos: 1.2 GB · Logs: 34 MB".</summary>
    [ObservableProperty]
    private string? _storageText;

    /// <summary>Whether there are converted-ahead videos to clear.</summary>
    [ObservableProperty]
    private bool _hasPreparedVideos;

    /// <summary>Whether clearing the prepared videos is safe right now; while a stream runs it isn't.</summary>
    public Func<bool>? CanClearPrepared { get; set; }

    private CancellationTokenSource? _storageRefresh;

    private void DebounceStorageRefresh()
    {
        _storageRefresh?.Cancel();
        var refreshing = new CancellationTokenSource();
        _storageRefresh = refreshing;
        _ = RefreshStorageLaterAsync(refreshing.Token);
    }

    private async Task RefreshStorageLaterAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(800, cancellationToken);
            await RefreshStorageAsync();
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Remembers how much room Streamit's own folders take.</summary>
    [RelayCommand]
    private async Task RefreshStorageAsync()
    {
        try
        {
            var (prepared, thumbnails, logs) = await DiskUsage.MeasureAsync();
            HasPreparedVideos = prepared > 0;
            StorageText = $"Prepared videos: {DiskUsage.Format(prepared)} · Thumbnails: {DiskUsage.Format(thumbnails)} · Logs: {DiskUsage.Format(logs)}";
        }
        catch (Exception)
        {
            StorageText = null;
        }
    }

    /// <summary>Deletes the converted-ahead videos, which are remade when they are needed again.</summary>
    [RelayCommand]
    private async Task ClearPreparedAsync()
    {
        if (IsBusy || CanClearPrepared?.Invoke() is false)
            return;

        try
        {
            DiskUsage.ClearPrepared();
        }
        catch (Exception e)
        {
            Status = $"Could not clear the prepared videos: {e.Message}";
        }

        await RefreshStorageAsync();
    }

    /// <summary>The videos to play, in order.</summary>
    public ObservableCollection<VideoItemViewModel> Videos { get; } = [];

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
            {
                var item = new VideoItemViewModel(video);
                Videos.Add(item);
                _ = item.LoadThumbnailAsync(loading.Token);
            }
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
            var item = new VideoItemViewModel(path);
            Videos.Add(item);
            _ = item.LoadThumbnailAsync(CancellationToken.None);
            if (Folder.Length is 0)
                Folder = Path.GetDirectoryName(path) ?? "";
        }
    }

    [RelayCommand]
    private void RemoveVideo(VideoItemViewModel video) => Videos.Remove(video);

    /// <summary>Moves one video up or down the playlist. The on-air video can't move while streaming.</summary>
    [RelayCommand]
    private void MoveUp(VideoItemViewModel video)
    {
        var index = Videos.IndexOf(video);
        if (index > 0)
            Videos.Move(index, index - 1);
    }

    [RelayCommand]
    private void MoveDown(VideoItemViewModel video)
    {
        var index = Videos.IndexOf(video);
        if (index >= 0 && index < Videos.Count - 1)
            Videos.Move(index, index + 1);
    }

    /// <summary>
    /// Moves one video to where another stands, for dropping a row onto another. Dropping on itself,
    /// or one step down onto its own gap, changes nothing.
    /// </summary>
    public void MoveTo(string path, int index)
    {
        var current = -1;
        for (var i = 0; i < Videos.Count; i++)
            if (Videos[i].Path == path)
            {
                current = i;
                break;
            }

        if (current < 0 || current == index || current + 1 == index)
            return;

        Videos.Move(current, current < index ? index - 1 : index);
    }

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
            var choice = QualityChoice(out var problem);
            if (problem is not null)
            {
                Status = problem;
                return;
            }

            var settings = new LivestreamSettings { Encoder = Encoder };
            if (choice is { } quality)
            {
                settings.VideoBitrateKbps = quality.BitrateKbps;
                settings.Resolution = quality.Size;
                settings.FrameRate = quality.FrameRate;
            }

            if (ConvertAhead)
            {
                if (choice is not { } converted)
                {
                    Status = "Converting ahead needs a chosen quality; pick one or turn it off.";
                    return;
                }

                videos = await ConvertAheadAsync(converted.BitrateKbps, converted.Size, converted.FrameRate, converting.Token);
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
            _ = RefreshStorageAsync();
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

    /// <summary>Videos are converted into Streamit's data folder, where they survive restarts.</summary>
    private static string PrepareFolder() => DiskUsage.PreparedFolder;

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
