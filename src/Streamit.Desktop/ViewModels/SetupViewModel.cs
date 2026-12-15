using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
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
    // The converted copy of each video in the stream that is live, so the live queue and the
    // playlist can tell each other which video they mean. Empty when the originals stream.
    private Dictionary<string, string> _copies = new(StringComparer.Ordinal);
    private CancellationTokenSource? _savingKey;
    private CancellationTokenSource? _converting;
    private bool _applying;

    public SetupViewModel(Keychain keychain, AppSettings? settings = null)
    {
        _keychain = keychain;
        KeychainProblem = keychain.Problem;
        Apply(settings);

        // The empty-state hint, the count and the search results follow the list.
        Videos.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasVideos));
            OnPropertyChanged(nameof(PlaylistSummary));
            ShowSearchResults();
        };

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
        ShowQualityDetails = false; // Restoring the fields marks them custom; they stay folded until asked for
        _ = LoadSourcesAsync(settings);
    }

    /// <summary>The saved sources, in their order; an older version's single folder becomes one.</summary>
    private async Task LoadSourcesAsync(AppSettings settings)
    {
        foreach (var saved in settings.Sources ?? [])
            await AddSourceAsync(saved.Folder, saved.Enabled, saved.Excluded, save: false);

        if (settings.Sources is null && settings.Folder is { } folder && Directory.Exists(folder))
            await AddSourceAsync(folder);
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
            Sources = [.. Sources.Select(source => new SavedSource(source.Folder, source.IsEnabled, [.. source.Source.Excluded]))],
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
    /// <remarks>Gets the question, the words on the button that goes on, and whether that can't be undone.</remarks>
    public Func<string, string, bool, Task<bool>>? Confirm { get; set; }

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

    /// <summary>What to look for in the playlist's video names.</summary>
    [ObservableProperty]
    private string _search = "";

    /// <summary>What to look for among the excluded videos.</summary>
    [ObservableProperty]
    private string _excludedSearch = "";

    partial void OnSearchChanged(string value) => ShowSearchResults();

    partial void OnExcludedSearchChanged(string value) => ShowExcludedSearchResults();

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

    /// <summary>Whether the resolution, frame rate and bitrate fields are shown under the preset.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QualityDetailsText))]
    private bool _showQualityDetails;

    public string QualityDetailsText => ShowQualityDetails ? "Hide details" : "Customize";

    [RelayCommand]
    private void ToggleQualityDetails() => ShowQualityDetails = !ShowQualityDetails;

    partial void OnPresetChanged(QualityPreset value)
    {
        OnPropertyChanged(nameof(Unchanged));

        // Picking Custom asks for the fields.
        if (value == QualityPreset.CustomPreset && !_applying)
            ShowQualityDetails = true;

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

    /// <summary>The videos to play, in order: every ticked source's, less the excluded ones, and any dropped in.</summary>
    public ObservableCollection<VideoItemViewModel> Videos { get; } = [];

    /// <summary>The playlist's videos whose names match the search, in play order.</summary>
    public ObservableCollection<VideoItemViewModel> VisibleVideos { get; } = [];

    /// <summary>The folders the playlist draws from, saved between runs.</summary>
    public ObservableCollection<SourceViewModel> Sources { get; } = [];

    /// <summary>Every source's excluded videos, to search and include again.</summary>
    public ObservableCollection<VideoItemViewModel> ExcludedVideos { get; } = [];

    /// <summary>The excluded videos whose names match their search.</summary>
    public ObservableCollection<VideoItemViewModel> VisibleExcluded { get; } = [];

    public bool HasSources => Sources.Count > 0;

    public bool HasExcluded => ExcludedVideos.Count > 0;

    /// <summary>The playlist's size, like "24 videos", and how many match the search.</summary>
    public string PlaylistSummary => Search.Trim().Length is 0
        ? Count(Videos.Count)
        : $"{VisibleVideos.Count} of {Count(Videos.Count)}";

    /// <summary>How many videos are excluded, for the list's heading.</summary>
    public string ExcludedSummary => ExcludedVideos.Count is 0 ? "No excluded videos" : $"Excluded ({ExcludedVideos.Count})";

    private static string Count(int count) => count is 1 ? "1 video" : $"{count} videos";

    /// <summary>Saved sources changed, so the settings should be written now rather than only on close.</summary>
    public event EventHandler? SourcesChanged;

    /// <summary>New videos turned up in a ticked source; the live queue takes them too.</summary>
    public event EventHandler<IReadOnlyList<string>>? VideosFound;

    /// <summary>A video was excluded; the live queue drops it too.</summary>
    public event EventHandler<string>? VideoExcluded;

    public bool NeedsKey => Destination is not StreamDestination.Local;

    /// <summary>The Go live button's words, naming where the stream goes.</summary>
    public string GoLiveText => Destination switch
    {
        StreamDestination.YouTube => "Go live on YouTube",
        StreamDestination.Twitch => "Go live on Twitch",
        _ => "Start a local test stream",
    };

    partial void OnDestinationChanged(StreamDestination value)
    {
        OnPropertyChanged(nameof(NeedsKey));
        OnPropertyChanged(nameof(GoLiveText));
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

    /// <summary>
    /// Adds a folder as a source, ticked unless saved otherwise, and watches it for new videos.
    /// A folder already among the sources is left as it is.
    /// </summary>
    public async Task AddSourceAsync(string folder, bool isEnabled = true, IEnumerable<string>? excluded = null, bool save = true)
    {
        var source = new SourceViewModel(folder, isEnabled, excluded);
        if (Sources.Any(other => other.Folder == source.Folder))
        {
            source.Dispose();
            return;
        }

        Status = null;
        Sources.Add(source);
        OnPropertyChanged(nameof(HasSources));
        source.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(SourceViewModel.IsEnabled))
                _ = ToggleSourceAsync(source);
        };
        source.StartWatching(() => Dispatcher.UIThread.Post(() => _ = ScanAsync(source)));

        await ScanAsync(source);
        if (save)
            SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Lists a source again and brings the playlist in line: videos gone from the folder leave it,
    /// and new ones join its end while the source is ticked.
    /// </summary>
    private async Task ScanAsync(SourceViewModel source)
    {
        var listed = await source.RefreshAsync(CancellationToken.None);
        if (!Sources.Contains(source))
            return;

        // Runs on the UI thread from here on, so two scans can't both add the same video.
        var present = listed.ToHashSet(StringComparer.Ordinal);
        foreach (var gone in Videos.Where(video => video.Source == source && !present.Contains(video.Path)).ToList())
            Videos.Remove(gone);

        if (source.IsEnabled)
        {
            var queued = Videos.Where(video => video.Source == source).Select(video => video.Path).ToHashSet(StringComparer.Ordinal);
            var added = listed.Where(video => !queued.Contains(video) && !source.Source.Excluded.Contains(video)).ToList();
            foreach (var video in added)
                Add(new VideoItemViewModel(video, source));

            if (added.Count > 0)
                VideosFound?.Invoke(this, added);
        }

        ShowExcluded();
    }

    private async Task ToggleSourceAsync(SourceViewModel source)
    {
        if (source.IsEnabled)
            await ScanAsync(source);
        else
            foreach (var video in Videos.Where(video => video.Source == source).ToList())
                Videos.Remove(video);

        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Forgets a source: its videos leave the playlist and it is no longer watched.</summary>
    [RelayCommand]
    private async Task RemoveSourceAsync(SourceViewModel source)
    {
        var excluded = source.Source.Excluded.Count;
        var question = $"Remove {source.Name} from the sources? Its videos leave the playlist"
            + (excluded > 0 ? $", and the {excluded} videos excluded from it are forgotten." : ".")
            + " The folder and its videos stay on disk.";
        if (Confirm is { } confirm && !await confirm(question, "Remove", true))
            return;

        if (!Sources.Remove(source))
            return;

        source.Dispose();
        foreach (var video in Videos.Where(video => video.Source == source).ToList())
            Videos.Remove(video);

        OnPropertyChanged(nameof(HasSources));
        ShowExcluded();
        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Adds dropped or picked videos to the end of the playlist, for this run only.</summary>
    public void AddVideos(IEnumerable<string> paths)
    {
        foreach (var path in paths.Where(path => File.Exists(path) && FolderSource.VideoExtensions.Contains(Path.GetExtension(path))))
            Add(new VideoItemViewModel(path));
    }

    private void Add(VideoItemViewModel video)
    {
        Videos.Add(video);
        _ = video.LoadThumbnailAsync(CancellationToken.None);
    }

    /// <summary>
    /// Leaves a video out of the playlist. One from a source stays excluded from it, also in later
    /// runs, until it is included again; one dropped in on its own is simply taken out.
    /// </summary>
    [RelayCommand]
    private void ExcludeVideo(VideoItemViewModel video)
    {
        Videos.Remove(video);
        if (video.Source is not { } source)
            return;

        source.Source.Exclude(video.Path);
        source.UpdateSummary();
        ShowExcluded();
        VideoExcluded?.Invoke(this, _copies.GetValueOrDefault(video.Path, video.Path));
        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Excludes the video the live queue plays from this path, which may be a converted copy.</summary>
    public void ExcludeVideo(string path)
    {
        var original = _copies.FirstOrDefault(copy => copy.Value == path).Key ?? path;
        if (Videos.FirstOrDefault(video => video.Path == original) is { } video)
            ExcludeVideo(video);
    }

    /// <summary>Puts an excluded video back at the end of the playlist, when its source is ticked.</summary>
    [RelayCommand]
    private void IncludeVideo(VideoItemViewModel video)
    {
        if (video.Source is not { } source || !source.Source.Include(video.Path))
            return;

        source.UpdateSummary();
        if (source.IsEnabled)
        {
            Add(new VideoItemViewModel(video.Path, source));
            VideosFound?.Invoke(this, [video.Path]);
        }

        ShowExcluded();
        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Lists every source's excluded videos that are still in its folder, keeping their thumbnails.</summary>
    private void ShowExcluded()
    {
        var known = ExcludedVideos.ToDictionary(video => video.Path, StringComparer.Ordinal);
        ExcludedVideos.Clear();
        foreach (var source in Sources)
            foreach (var path in source.Videos.Where(source.Source.Excluded.Contains))
            {
                if (!known.TryGetValue(path, out var video))
                {
                    video = new VideoItemViewModel(path, source);
                    _ = video.LoadThumbnailAsync(CancellationToken.None);
                }
                ExcludedVideos.Add(video);
            }

        OnPropertyChanged(nameof(HasExcluded));
        OnPropertyChanged(nameof(ExcludedSummary));
        ShowExcludedSearchResults();
    }

    private void ShowSearchResults()
    {
        Filter(Videos, VisibleVideos, Search);
        OnPropertyChanged(nameof(PlaylistSummary));
    }

    private void ShowExcludedSearchResults() => Filter(ExcludedVideos, VisibleExcluded, ExcludedSearch);

    /// <summary>Fills <paramref name="shown"/> with the videos whose name or source holds every word searched for.</summary>
    private static void Filter(IEnumerable<VideoItemViewModel> videos, ObservableCollection<VideoItemViewModel> shown, string search)
    {
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        shown.Clear();
        foreach (var video in videos)
            if (words.All(word => video.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                    || video.SourceName.Contains(word, StringComparison.CurrentCultureIgnoreCase)))
                shown.Add(video);
    }

    /// <summary>
    /// Moves one video into another's place, for dropping a row onto another: dragged down, it lands
    /// after that row; dragged up, before it.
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

        if (current >= 0 && index >= 0 && index < Videos.Count && current != index)
            Videos.Move(current, index);
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task GoLiveAsync(CancellationToken cancellationToken)
    {
        Status = null;
        if (Videos.Count is 0)
        {
            Status = Sources.Count is 0 ? "Add a folder of videos, or drag some in." : "Tick a source with videos in it, or drag some in.";
            return;
        }

        if (NeedsKey && string.IsNullOrWhiteSpace(StreamKey))
        {
            Status = $"Give your {Destination} stream key.";
            return;
        }

        if (Destination is StreamDestination.Twitch && Confirm is { } confirm
            && !await confirm("If this stream is a rerun, mark it as one in your Twitch dashboard once it is live.", "Go live", false))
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

            if (!ConvertAhead)
                _copies = new(StringComparer.Ordinal);

            var playlist = new Playlist();
            foreach (var video in videos)
                playlist.Add(video);
            if (Shuffle)
                playlist.Shuffle();

            GoLiveRequested?.Invoke(this, new GoLiveRequest(playlist, settings, Destination, StreamKey.Trim(), Converted: ConvertAhead));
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
        if (Sources.Where(source => source.IsEnabled).Select(source => StreamConfig.GetPrepareFolderProblem(source.Folder, prepareFolder))
                .OfType<string>().FirstOrDefault() is { } problem)
        {
            Status = problem;
            return [];
        }

        Directory.CreateDirectory(prepareFolder);
        var profile = new ConversionProfile(size, frameRate, bitrateKbps) { Encoder = Encoder };
        var converted = new List<string>();
        var copies = new Dictionary<string, string>(StringComparer.Ordinal);
        var failed = 0;

        for (var i = 0; i < Videos.Count; i++)
        {
            var item = Videos[i];
            var output = PreparedPath(prepareFolder, item);
            ConversionProgress = i * 100 / Videos.Count;

            try
            {
                item.State = VideoItemViewModel.PlayState.Converting;
                await VideoConvert.ConvertAsync(item.Path, output, profile, cancellationToken);
                item.State = VideoItemViewModel.PlayState.Ready;
                converted.Add(output);
                copies[item.Path] = output;
            }
            catch (InvalidOperationException)
            {
                item.State = VideoItemViewModel.PlayState.Failed;
                failed++;
            }
        }

        ConversionProgress = 100;
        _copies = copies;
        if (failed > 0)
            Status = $"{failed} of {Videos.Count} videos could not be converted; the stream leaves them out.";

        return converted;
    }

    /// <summary>Videos are converted into Streamit's data folder, where they survive restarts.</summary>
    private static string PrepareFolder() => DiskUsage.PreparedFolder;

    /// <summary>
    /// Where one video's converted copy goes inside the prepare folder: each source in a folder of its
    /// own, named after it and told apart by its path, keeping its videos' places in it. Videos dropped
    /// in on their own are converted under their own name.
    /// </summary>
    private static string PreparedPath(string prepareFolder, VideoItemViewModel video)
    {
        if (video.Source is not { } source)
            return Path.ChangeExtension(Path.Combine(prepareFolder, Path.GetFileName(video.Path)), ".mp4");

        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.Folder)))[..8].ToLowerInvariant();
        return VideoConvert.GetPreparedPath(source.Folder, Path.Combine(prepareFolder, $"{source.Name}-{id}"), video.Path);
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
