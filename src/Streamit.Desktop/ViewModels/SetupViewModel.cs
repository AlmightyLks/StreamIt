using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Streamit.Desktop.Services;
using Streamit.Engine;
using Streamit.Engine.Sources;
using Streamit.Engine.Twitch;
using Streamit.Engine.YouTube;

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
        new("1440p60, 12000 kbit/s", false, new VideoSize(2560, 1440), 60, 12000),
        new("1440p30, 9000 kbit/s", false, new VideoSize(2560, 1440), 30, 9000),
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
    private readonly SemaphoreSlim _convertLock = new(1, 1);
    private bool _applying;

    public SetupViewModel(Keychain keychain, AppSettings? settings = null)
    {
        _keychain = keychain;
        KeychainProblem = keychain.Problem;
        Twitch = new TwitchViewModel(keychain);
        Twitch.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(TwitchViewModel.ChangeCategory))
                OnPropertyChanged(nameof(ShowsCategories));
        };
        Apply(settings);
        ShowHistory();

        // The empty-state hint, the count and the search results follow the list.
        Videos.CollectionChanged += (_, args) =>
        {
            if (_changingMany)
                _manyChanged = true;
            else
                VideosChanged(args);
        };

        // A new frame in the cache changes what the folders take; follow it, a moment after the
        // last of a folder's frames lands.
        Thumbnails.CacheChanged += () => Dispatcher.UIThread.Post(DebounceStorageRefresh);

        _ = RefreshStorageAsync();
    }

    // ----------------------------------------------------------------
    // Configuration profiles: named setups to switch between and export
    // ----------------------------------------------------------------

    /// <summary>The store of named profiles; set by the app once at start-up.</summary>
    public ProfileStore? Profiles { get; set; }

    /// <summary>The profile names, for the picker.</summary>
    public ObservableCollection<string> ProfileNames { get; } = [];

    /// <summary>The name of the profile in use now.</summary>
    [ObservableProperty]
    private string _activeProfileName = "Default";

    /// <summary>Asks for a profile name, with an optional current value; null when cancelled. Wired up by the view.</summary>
    public Func<string, string?, Task<string?>>? PromptForName { get; set; }

    /// <summary>Asks where to save an export; null when cancelled. Wired up by the view.
    /// The argument is whether the export includes secrets, for the suggested file name.</summary>
    public Func<bool, Task<string?>>? PickSaveFile { get; set; }

    /// <summary>Asks which file to import; null when cancelled. Wired up by the view.</summary>
    public Func<Task<string?>>? PickOpenFile { get; set; }

    /// <summary>
    /// Shows the export dialog with the secrets checkbox; null when cancelled. Wired up by the view.
    /// </summary>
    public Func<Task<ExportOptions?>>? ShowExportDialog { get; set; }

    /// <summary>The Twitch sign-in store, for reading the token when an export includes secrets.</summary>
    public ITwitchSignInStore? TwitchSignInStore { get; set; }

    /// <summary>Loads the profile list into the picker and selects the active one.</summary>
    public void LoadProfiles()
    {
        if (Profiles is not { } store)
            return;
        ProfileNames.Clear();
        foreach (var profile in store.Profiles)
            ProfileNames.Add(profile.Name);
        ActiveProfileName = store.ActiveProfile;
    }

    /// <summary>Saves the current setup into the active profile and to disk.</summary>
    public void SaveActiveProfile()
    {
        if (Profiles is not { } store)
            return;
        store.Upsert(new ConfigProfile(ActiveProfileName, Capture()));
        store.SetActive(ActiveProfileName);
        store.Save();
    }

    /// <summary>
    /// Switches to another profile: the current setup is saved into the one in use, then the
    /// chosen one's settings replace it. The sources are rebuilt from the new profile.
    /// </summary>
    public void SwitchToProfile(string name)
    {
        if (IsLive || Profiles is not { } store || name == ActiveProfileName || store.Find(name) is not { } profile)
            return;

        SaveActiveProfile();
        ResetForProfile();
        ActiveProfileName = name;
        store.SetActive(name);
        store.Save();
        Apply(profile.Settings);
        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Clears the setup so another profile's settings can take their place.</summary>
    private void ResetForProfile()
    {
        foreach (var source in Sources.ToList())
            source.Dispose();
        Sources.Clear();
        Videos.Clear();
        VisibleVideos.Clear();
        ExcludedVideos.Clear();
        VisibleExcluded.Clear();
        _untickedVideos.Clear();
        _copies = new(StringComparer.Ordinal);
        Search = "";
        ExcludedSearch = "";
        Status = null;
        OnPropertyChanged(nameof(HasSources));
        OnPropertyChanged(nameof(HasVideos));
        OnPropertyChanged(nameof(HasExcluded));
        LoadingChanged();
    }

    /// <summary>Creates a new profile with the current setup, and switches to it.</summary>
    [RelayCommand]
    private async Task NewProfileAsync()
    {
        if (IsLive || Profiles is not { } store || PromptForName is not { } prompt)
            return;
        var name = await prompt("Name the new configuration", null);
        if (string.IsNullOrWhiteSpace(name))
            return;
        name = name.Trim();
        if (store.Find(name) is not null)
        {
            Status = $"A configuration named \"{name}\" exists already.";
            return;
        }

        SaveActiveProfile();
        store.Upsert(new ConfigProfile(name, Capture()));
        store.SetActive(name);
        store.Save();
        ProfileNames.Add(name);
        ActiveProfileName = name;
        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Creates a copy of the current profile under a new name, and switches to it.</summary>
    [RelayCommand]
    private async Task CloneProfileAsync()
    {
        if (IsLive || Profiles is not { } store || PromptForName is not { } prompt)
            return;

        var name = await prompt("Name the cloned configuration", $"{ActiveProfileName} copy");
        if (string.IsNullOrWhiteSpace(name))
            return;
        name = name.Trim();
        if (store.Find(name) is not null)
        {
            Status = $"A configuration named \"{name}\" exists already.";
            return;
        }

        SaveActiveProfile();
        if (store.Find(ActiveProfileName) is not { } current)
            return;

        store.Upsert(new ConfigProfile(name, current.Settings));
        store.SetActive(name);
        store.Save();
        ProfileNames.Add(name);
        ActiveProfileName = name;
        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Renames the active profile.</summary>
    [RelayCommand]
    private async Task RenameProfileAsync()
    {
        if (IsLive || Profiles is not { } store || PromptForName is not { } prompt)
            return;
        var name = await prompt("Rename the configuration", ActiveProfileName);
        if (string.IsNullOrWhiteSpace(name))
            return;
        name = name.Trim();
        if (name == ActiveProfileName)
            return;
        if (!store.Rename(ActiveProfileName, name))
        {
            Status = $"A configuration named \"{name}\" exists already.";
            return;
        }

        var index = ProfileNames.IndexOf(ActiveProfileName);
        ProfileNames[index] = name;
        ActiveProfileName = name;
        store.Save();
        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Deletes the active profile, switching to the first one left.</summary>
    [RelayCommand]
    private async Task DeleteProfileAsync()
    {
        if (IsLive || Profiles is not { } store || Confirm is not { } confirm)
            return;
        if (store.Profiles.Count <= 1)
        {
            Status = "The last configuration can't be deleted.";
            return;
        }
        if (!await confirm($"Delete the configuration \"{ActiveProfileName}\"?", "Delete", true))
            return;

        var old = ActiveProfileName;
        store.Remove(old);
        ProfileNames.Remove(old);
        var next = store.Profiles[0];
        store.SetActive(next.Name);
        store.Save();
        ResetForProfile();
        ActiveProfileName = next.Name;
        Apply(next.Settings);
        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Exports the current setup as a JSON file. Secrets (the stream key and Twitch sign-in) are
    /// left out unless the user explicitly asks to include them, after a clear warning.
    /// </summary>
    [RelayCommand]
    private async Task ExportProfileAsync()
    {
        if (ShowExportDialog is not { } showDialog || PickSaveFile is not { } pickFile)
            return;

        var options = await showDialog();
        if (options is null)
            return;

        var path = await pickFile(options.IncludeSecrets);
        if (path is null)
            return;

        // Exported files carry the streamit- prefix, and a file with secrets also carries -SECRETS,
        // so it is never mistaken for a safe one.
        {
            var folder = Path.GetDirectoryName(path) ?? "";
            var name = Path.GetFileNameWithoutExtension(path);
            var extension = Path.GetExtension(path);

            if (!name.StartsWith("streamit-", StringComparison.OrdinalIgnoreCase))
                name = $"streamit-{name}";
            if (options.IncludeSecrets && !name.EndsWith("-SECRETS", StringComparison.OrdinalIgnoreCase))
                name = $"{name}-SECRETS";

            path = Path.Combine(folder, $"{name}{extension}");
        }

        try
        {
            var export = await ConfigExporter.CreateAsync(
                Capture(),
                _keychain,
                TwitchSignInStore ?? new TwitchKeychainStore(_keychain),
                options.IncludeSecrets);

            // Content paths inside the export's folder become relative, so the file stays
            // usable when moved to another machine with the same folder layout.
            var exportDir = Path.GetDirectoryName(Path.GetFullPath(path))!;
            export = ConfigExporter.RelativizePaths(export, exportDir);

            ConfigExporter.Write(export, path);
            Status = $"Exported to {path}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not export: {e.Message}";
        }
    }

    /// <summary>
    /// Imports a configuration from a JSON file into the current profile, replacing its settings.
    /// When the file carries secrets, asks before storing them in the credential store.
    /// </summary>
    [RelayCommand]
    private async Task ImportProfileAsync()
    {
        if (IsLive || PickOpenFile is not { } pickFile)
            return;

        var path = await pickFile();
        if (path is null)
            return;

        try
        {
            var settings = ConfigExporter.Read(path);

            // Relative content paths resolve against the folder the file was read from.
            var importDir = Path.GetDirectoryName(Path.GetFullPath(path))!;
            settings = ConfigExporter.ResolvePaths(settings, importDir);

            if (Confirm is { } confirm
                && !await confirm($"Replace the configuration \"{ActiveProfileName}\" with the one from {System.IO.Path.GetFileName(path)}?", "Import", true))
                return;

            // Secrets in the file go into the credential store only when the user agrees.
            if (settings.Secrets is { } secrets && Confirm is { } confirmSecrets
                && await confirmSecrets("This file contains a stream key and Twitch sign-in. Store them in your credential store?", "Store secrets", true))
            {
                if (secrets.StreamKey is { } key && settings.Destination is { } destination)
                    await _keychain.SetAsync(destination, key);
                if (secrets.TwitchSignIn is { } signIn && TwitchSignInStore is { } store)
                    await store.SaveAsync(signIn, CancellationToken.None);
            }

            // The imported secrets must not linger in the applied settings.
            settings = settings with { Secrets = null };

            ResetForProfile();
            Apply(settings);
            SaveActiveProfile();
            SourcesChanged?.Invoke(this, EventArgs.Empty);
            Status = $"Imported from {System.IO.Path.GetFileName(path)}.";
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status = $"Could not import: {e.Message}";
        }
    }

    private bool _changingMany;
    private bool _manyChanged;

    /// <summary>
    /// Makes many changes to the list and follows them once at the end, so adding a channel's
    /// thousands of videos filters the list once rather than once per video.
    /// </summary>
    private void ChangeManyVideos(Action change)
    {
        _changingMany = true;
        try
        {
            change();
        }
        finally
        {
            _changingMany = false;
            if (_manyChanged)
            {
                _manyChanged = false;
                VideosChanged(null);
            }
        }
    }

    /// <summary>Shows the list as it is now, after one change or, with none given, after many.</summary>
    private void VideosChanged(NotifyCollectionChangedEventArgs? change)
    {
        OnPropertyChanged(nameof(HasVideos));
        OnPropertyChanged(nameof(ShowsEmptyHint));
        OnPropertyChanged(nameof(ShowsLoading));
        OnPropertyChanged(nameof(PlaylistSummary));
        OnPropertyChanged(nameof(HasStreamedVideos));
        OnPropertyChanged(nameof(AllConverted));
        OnPropertyChanged(nameof(ConversionCountText));
        OnPropertyChanged(nameof(ConversionPending));
        ShowResumePoint();

        // A drag moves one row; moving just that one keeps the other rows, and the scroll, where they are.
        if (change is { Action: NotifyCollectionChangedAction.Move, NewItems: [VideoItemViewModel moved] }
            && VisibleVideos.IndexOf(moved) is >= 0 and var from)
        {
            VisibleVideos.Move(from, Videos.Take(change.NewStartingIndex).Count(VisibleVideos.Contains));
            StampNumbers();
        }
        else
            ShowSearchResults();
    }

    /// <summary>Numbers the visible rows from 1, so each shows its place in the list.</summary>
    private void StampNumbers()
    {
        for (var i = 0; i < VisibleVideos.Count; i++)
            VisibleVideos[i].Number = i + 1;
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

        YtDlpPath = settings.YtDlp;
        Twitch.Apply(settings);
        Volume = Math.Clamp(settings.Volume ?? Volume, 0, 100);
        ConvertAhead = settings.ConvertAhead ?? ConvertAhead;
        Resume = settings.Resume ?? Resume;
        if (settings.ProcessedFolder is { } processedFolder && Directory.Exists(processedFolder))
            ProcessedFolder = processedFolder;
        LoggingEnabled = settings.LoggingEnabled ?? false;
        ShowQualityDetails = false; // Restoring the fields marks them custom; they stay folded until asked for
        // Defer source loading until after the first render, so a large cache doesn't block it.
        Dispatcher.UIThread.Post(() => _ = LoadSourcesAsync(settings), DispatcherPriority.Background);
    }

    /// <summary>The saved sources, in their order; an older version's single folder becomes one.</summary>
    private async Task LoadSourcesAsync(AppSettings settings)
    {
        _loadingSaved = true;
        LoadingChanged();
        try
        {
            // Start them all without awaiting, so each source's Add runs on the UI thread and the
            // listings load in parallel rather than one after another.
            var tasks = new List<Task>();
            foreach (var saved in settings.Sources ?? [])
            {
                if (saved is { YouTube: { } url, Mode: { } mode })
                    tasks.Add(AddYouTubeSourceAsync(url, mode, saved.Title ?? url, saved.Enabled, saved.Excluded, save: false,
                        tabs: saved.Tabs ?? YouTubeTabs.Videos, autoUpdate: saved.AutoUpdate ?? true));
                else if (saved.Folder is { } savedFolder)
                    tasks.Add(AddSourceAsync(savedFolder, saved.Enabled, saved.Excluded, save: false, autoUpdate: saved.AutoUpdate ?? true));
            }

            if (settings.Sources is null && settings.Folder is { } folder && Directory.Exists(folder))
                tasks.Add(AddSourceAsync(folder));

            await Task.WhenAll(tasks);
            RestoreCopies();
            ApplyVideoOrder(settings.VideoOrder);
        }
        finally
        {
            _loadingSaved = false;
            LoadingChanged();
        }
    }

    /// <summary>
    /// The saved play order as source-indexed entries: a file name within its source folder, or a
    /// YouTube video id. Videos added by hand get source -1 with their full path or URL.
    /// </summary>
    internal VideoOrderEntry ToOrderEntry(VideoItemViewModel video)
    {
        if (video.Source is not { } source)
            return new VideoOrderEntry(-1, video.Path);

        var index = Sources.IndexOf(source);
        if (index < 0)
            return new VideoOrderEntry(-1, video.Path);

        if (source.IsYouTube)
            return new VideoOrderEntry(index, YouTubeIdOf(video.Path) ?? video.Path);

        return new VideoOrderEntry(index, Path.GetRelativePath(source.Folder ?? "", video.Path));
    }

    /// <summary>The YouTube video id out of a watch URL, or null when the path isn't one.</summary>
    internal static string? YouTubeIdOf(string path)
    {
        if (!path.Contains("youtube.com/watch", StringComparison.OrdinalIgnoreCase)
            && !path.Contains("youtu.be/", StringComparison.OrdinalIgnoreCase))
            return null;

        if (Uri.TryCreate(path, UriKind.Absolute, out var uri))
        {
            var query = uri.Query;
            var vStart = query.IndexOf("v=", StringComparison.Ordinal);
            if (vStart >= 0)
            {
                var id = query[(vStart + 2)..].Split('&')[0];
                if (id.Length > 0)
                    return id;
            }

            // youtu.be/VIDEO_ID format.
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length > 0 && uri.Host.Contains("youtu.be", StringComparison.OrdinalIgnoreCase))
                return segments[0];
        }
        return null;
    }

    /// <summary>
    /// Rearranges the playlist into the saved play order. Videos in the saved order take their
    /// places; ones not listed (new since the save) keep their relative order at the end; listed
    /// ones gone from disk are simply absent. Does nothing when the order already matches.
    /// </summary>
    private void ApplyVideoOrder(VideoOrderEntry[]? order)
    {
        if (order is null || order.Length == 0 || Videos.Count < 2)
            return;

        // Resolve each entry to the full path or URL the playlist knows it by.
        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < order.Length; i++)
        {
            var full = ResolveOrderEntry(order[i]);
            if (full is not null)
                rank.TryAdd(full, i);
        }

        var ordered = Videos
            .Select((video, index) => (Video: video, Index: index))
            .OrderBy(x => rank.TryGetValue(x.Video.Path, out var r) ? r : int.MaxValue)
            .ThenBy(x => x.Index)
            .Select(x => x.Video)
            .ToList();

        // Already in order; nothing to do.
        if (ordered.SequenceEqual(Videos))
            return;

        ChangeManyVideos(() =>
        {
            Videos.Clear();
            foreach (var video in ordered)
                Videos.Add(video);
        });
    }

    /// <summary>The full path or URL an order entry refers to, or null when its source is gone.</summary>
    internal string? ResolveOrderEntry(VideoOrderEntry entry)
    {
        if (entry.Source < 0 || entry.Source >= Sources.Count)
            return entry.Source < 0 ? entry.Id : null;

        var source = Sources[entry.Source];
        if (source.IsYouTube)
            return $"https://www.youtube.com/watch?v={entry.Id}";

        return source.Folder is { } folder ? Path.Combine(folder, entry.Id) : null;
    }

    /// <summary>
    /// Remembers the converted copies already on disk, so a cancelled or earlier run's conversion
    /// is picked up without converting again. Called after sources load and when converting ahead
    /// is turned on.
    /// </summary>
    private void RestoreCopies()
    {
        if (!ConvertAhead || Videos.Count is 0)
            return;

        // No valid quality (e.g. the "unchanged" preset) means no copies can match; clear them.
        var choice = QualityChoice(out _);
        if (choice is not { } quality)
        {
            _copies = new(StringComparer.Ordinal);
            OnPropertyChanged(nameof(AllConverted));
            OnPropertyChanged(nameof(ConversionCountText));
            OnPropertyChanged(nameof(ConversionPending));
            return;
        }

        var qualitySuffix = QualitySuffix(quality.Size, quality.FrameRate, quality.BitrateKbps);
        var prepareFolder = PrepareFolder();
        var copies = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var video in Videos)
        {
            var output = PreparedPath(prepareFolder, video, qualitySuffix);
            if (File.Exists(output))
                copies[video.Path] = output;
        }

        _copies = copies;
        OnPropertyChanged(nameof(AllConverted));
        OnPropertyChanged(nameof(ConversionCountText));
        OnPropertyChanged(nameof(ConversionPending));
    }

    private bool _loadingSaved;

    /// <summary>
    /// Whether videos are still on their way: the saved sources are being added, or a ticked one is
    /// being listed for the first time. The empty queue shows this rather than asking for videos.
    /// </summary>
    public bool IsLoading => _loadingSaved || Sources.Any(source => source is { IsLoading: true, IsEnabled: true });

    /// <summary>Whether the queue is empty with nothing on its way, so it asks for videos.</summary>
    public bool ShowsEmptyHint => !HasVideos && !IsLoading;

    /// <summary>Whether the queue is empty while videos are on their way.</summary>
    public bool ShowsLoading => !HasVideos && IsLoading;

    private void LoadingChanged()
    {
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(ShowsEmptyHint));
        OnPropertyChanged(nameof(ShowsLoading));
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

        return Twitch.Capture(new AppSettings
        {
            Destination = Destination.ToString(),
            Sources = [.. Sources.Select(source => source.IsYouTube
                ? new SavedSource(null, source.IsEnabled, [.. source.Source.Excluded], source.YouTubeUrl, source.Mode, source.Name, source.Tabs, source.AutoUpdate)
                : new SavedSource(source.Folder, source.IsEnabled, [.. source.Source.Excluded], AutoUpdate: source.AutoUpdate))],
            VideoOrder = Videos.Count > 0 ? [.. Videos.Select(ToOrderEntry)] : null,
            SendUnchanged = unchanged,
            Resolution = resolution,
            CustomResolution = customResolution,
            FrameRate = frameRate,
            BitrateKbps = bitrateKbps,
            Volume = Volume,
            Resume = Resume,
            ConvertAhead = ConvertAhead,
            ProcessedFolder = IsDefaultProcessedFolder ? null : ProcessedFolder,
            LoggingEnabled = LoggingEnabled,
            YtDlp = YtDlpPath,
        });
    }

    /// <summary>The yt-dlp program picked by hand; null to use one on the PATH.</summary>
    [ObservableProperty]
    private string? _ytDlpPath;

    /// <summary>The yt-dlp YouTube sources are read with: the one picked, else one on the PATH; null when there is none.</summary>
    public YtDlp? FindYtDlp() => YtDlp.Find(YtDlpPath) ?? (YtDlpPath is null ? null : YtDlp.Find());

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

    /// <summary>Whether any queued video plays straight from YouTube, which the speed test is for.</summary>
    public bool HasStreamedVideos => Videos.Any(video => YtDlp.IsWebAddress(video.Path));

    /// <summary>Whether the speed test is running.</summary>
    [ObservableProperty]
    private bool _isTesting;

    /// <summary>What the speed test is doing or found; null before it has run.</summary>
    [ObservableProperty]
    private string? _testResult;

    /// <summary>Whether the speed test found streaming keeps up easily, shown in green.</summary>
    [ObservableProperty]
    private bool _testPassed;

    /// <summary>Whether the speed test found streaming too slow or couldn't read the videos, shown in red.</summary>
    [ObservableProperty]
    private bool _testFailed;

    /// <summary>How much of each video the speed test reads.</summary>
    private static readonly TimeSpan TestSample = TimeSpan.FromSeconds(60);

    /// <summary>How many of the streamed videos the speed test tries.</summary>
    private const int TestedVideos = 3;

    /// <summary>
    /// Reads the first minute of the first few videos streamed from YouTube, the way the stream will,
    /// and says whether YouTube sends them fast enough to keep the stream fed.
    /// </summary>
    [RelayCommand(IncludeCancelCommand = true)]
    private async Task TestStreamingAsync(CancellationToken cancellationToken)
    {
        var streamed = Videos.Where(video => YtDlp.IsWebAddress(video.Path)).Take(TestedVideos).ToList();
        if (streamed.Count is 0)
            return;

        TestPassed = TestFailed = false;
        if (FindYtDlp() is not { } ytDlp)
        {
            TestFailed = true;
            TestResult = "Videos streamed from YouTube need yt-dlp. Add the YouTube source again to locate it.";
            return;
        }

        IsTesting = true;
        var speeds = new List<double>();
        try
        {
            for (var i = 0; i < streamed.Count; i++)
            {
                TestResult = $"Testing {i + 1} of {streamed.Count}: reading the first minute of {streamed[i].Name}…";
                try
                {
                    if (await Livestream.MeasureReadSpeedAsync(streamed[i].Path, ytDlp, TestSample, cancellationToken) is { } speed)
                        speeds.Add(speed);
                }
                catch (InvalidOperationException)
                {
                    // A video YouTube won't give is skipped while live too; the others still tell.
                }
            }

            var slowest = speeds.Count is 0 ? 0 : speeds.Min();
            TestFailed = slowest < 1.2;
            TestPassed = slowest >= 3;
            TestResult = speeds.Count is 0
                ? "YouTube didn't send any of the videos tried. Check the connection, or that the videos are public."
                : slowest switch
                {
                    < 1.2 => $"YouTube sends only {slowest:0.#}× as fast as the videos play, so the stream would stutter. Download this source instead.",
                    < 3 => $"YouTube sends {slowest:0.#}× as fast as the videos play: enough, with little to spare. Downloading is safer on a busy connection.",
                    _ => $"YouTube sends {slowest:0}× as fast as the videos play, or faster: streaming keeps up easily.",
                };
        }
        catch (OperationCanceledException)
        {
            TestResult = null;
        }
        finally
        {
            IsTesting = false;
        }
    }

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

    /// <summary>Set while a key is being loaded, so the load does not schedule a save of itself.</summary>
    private bool _suppressKeySave;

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
    private QualityPreset _preset = QualityPreset.All[4];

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
    [NotifyPropertyChangedFor(nameof(QualityFieldsShown))]
    private bool _showQualityDetails;

    /// <summary>Whether the quality fields show: always for Custom, which is nothing without them; on request for the others.</summary>
    public bool QualityFieldsShown => Preset == QualityPreset.CustomPreset || (ShowQualityDetails && !Unchanged);

    /// <summary>Whether the fields can be shown and hidden: not for Custom, which always shows them, nor for unchanged.</summary>
    public bool CanToggleQualityDetails => Preset != QualityPreset.CustomPreset && !Unchanged;

    public string QualityDetailsText => ShowQualityDetails ? "Hide details" : "Customize";

    [RelayCommand]
    private void ToggleQualityDetails() => ShowQualityDetails = !ShowQualityDetails;

    partial void OnPresetChanged(QualityPreset value)
    {
        OnPropertyChanged(nameof(Unchanged));
        OnPropertyChanged(nameof(QualityFieldsShown));
        OnPropertyChanged(nameof(CanToggleQualityDetails));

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
        QualityChanged();
    }

    /// <summary>Editing a field by hand leaves the named presets behind.</summary>
    private void MarkCustom()
    {
        if (_applying || Preset == QualityPreset.CustomPreset)
            return;
        Preset = QualityPreset.CustomPreset;
    }

    /// <summary>
    /// The quality changed, so converted copies made at the old quality no longer match. Re-scan
    /// the disk for copies at the new quality; if there are none, going live is blocked until
    /// the videos are converted again.
    /// </summary>
    private void QualityChanged()
    {
        if (_applying)
            return;
        RestoreCopies();
    }

    partial void OnSelectedResolutionChanged(ResolutionOption value)
    {
        OnPropertyChanged(nameof(CustomResolution));
        MarkCustom();
        QualityChanged();
    }

    partial void OnWidthTextChanged(string value)
    {
        MarkCustom();
        QualityChanged();
    }

    partial void OnHeightTextChanged(string value)
    {
        MarkCustom();
        QualityChanged();
    }

    partial void OnFrameRateChanged(int value)
    {
        MarkCustom();
        QualityChanged();
    }

    partial void OnBitrateTextChanged(string value)
    {
        MarkCustom();
        QualityChanged();
    }

    /// <summary>How loud the stream is, from 0 to 100 %.</summary>
    [ObservableProperty]
    private int _volume = 100;

    [ObservableProperty]
    private bool _convertAhead;

    partial void OnConvertAheadChanged(bool value)
    {
        if (value)
            RestoreCopies();
        OnPropertyChanged(nameof(AllConverted));
        OnPropertyChanged(nameof(ConversionCountText));
        OnPropertyChanged(nameof(ConversionPending));
    }

    /// <summary>Whether every queued video has a converted copy on disk.</summary>
    public bool AllConverted => Videos.All(video => _copies.TryGetValue(video.Path, out var copy) && File.Exists(copy));

    /// <summary>Whether converting ahead is on but videos are still unconverted, which blocks going live.</summary>
    public bool ConversionPending => ConvertAhead && Videos.Count > 0 && !AllConverted;

    /// <summary>How many queued videos are processed, out of how many are queued; null when the queue is empty.</summary>
    public string? ConversionCountText
    {
        get
        {
            if (Videos.Count is 0)
                return null;
            var converted = Videos.Count(video => _copies.TryGetValue(video.Path, out var copy) && File.Exists(copy));
            return $"{converted} of {Videos.Count} videos processed";
        }
    }

    /// <summary>The folder videos processed ahead of time go to.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProcessedFolderDisplay))]
    [NotifyPropertyChangedFor(nameof(IsDefaultProcessedFolder))]
    private string _processedFolder = DiskUsage.DefaultPreparedFolder;

    /// <summary>The folder logs are written to; fixed, not changeable.</summary>
    public string LogsFolder => DiskUsage.LogsFolder;

    /// <summary>Whether log files are written; off by default.</summary>
    [ObservableProperty]
    private bool _loggingEnabled;

    /// <summary>The processing folder as shown in the interface; "Default" when it is Streamit's own.</summary>
    public string ProcessedFolderDisplay => IsDefaultProcessedFolder ? "Default" : ProcessedFolder;

    /// <summary>Whether the processing folder is Streamit's own data folder rather than one picked by hand.</summary>
    public bool IsDefaultProcessedFolder => ProcessedFolder == DiskUsage.DefaultPreparedFolder;

    partial void OnProcessedFolderChanged(string value)
    {
        DiskUsage.PreparedFolder = value;
        _copies = new(StringComparer.Ordinal);
        RestoreCopies();
        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Asks the user for a folder; null when cancelled. Wired up by the view.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    /// <summary>Opens a folder in the system's file manager. Wired up by the view.</summary>
    public Func<string, Task>? OpenFolder { get; set; }

    /// <summary>Lets the user pick a different folder for processed videos.</summary>
    [RelayCommand]
    private async Task PickProcessedFolderAsync()
    {
        if (PickFolder is not { } pick || await pick() is not { } folder)
            return;
        ProcessedFolder = folder;
    }

    /// <summary>Opens the processing folder in the system's file manager.</summary>
    [RelayCommand]
    private async Task OpenProcessedFolderAsync()
    {
        if (OpenFolder is not { } open)
            return;
        Directory.CreateDirectory(ProcessedFolder);
        await open(ProcessedFolder);
    }

    /// <summary>Opens the logs folder in the system's file manager.</summary>
    [RelayCommand]
    private async Task OpenLogsFolderAsync()
    {
        if (OpenFolder is not { } open)
            return;
        Directory.CreateDirectory(LogsFolder);
        await open(LogsFolder);
    }

    /// <summary>Returns the processing folder to Streamit's own data folder.</summary>
    [RelayCommand]
    private void ResetProcessedFolder() => ProcessedFolder = DiskUsage.DefaultPreparedFolder;

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Whether a stream is running; the go-live button disables while it is.</summary>
    [ObservableProperty]
    private bool _isLive;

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

    /// <summary>Whether going live is possible right now; false while a stream runs.</summary>
    public Func<bool>? CanGoLive { get; set; }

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
            var (prepared, youTube, thumbnails, logs) = await DiskUsage.MeasureAsync();
            HasPreparedVideos = prepared > 0;
            StorageText = $"Processed videos: {DiskUsage.Format(prepared)}"
                + (youTube > 0 ? $" · YouTube downloads: {DiskUsage.Format(youTube)}" : "")
                + $" · Thumbnails: {DiskUsage.Format(thumbnails)} · Logs: {DiskUsage.Format(logs)}";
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

        if (Confirm is { } confirm
            && !await confirm("Delete all processed videos? They will need to be processed again before the next stream.", "Delete", true))
            return;

        try
        {
            DiskUsage.ClearPrepared();
            _copies = new(StringComparer.Ordinal);
            OnPropertyChanged(nameof(AllConverted));
            OnPropertyChanged(nameof(ConversionCountText));
            OnPropertyChanged(nameof(ConversionPending));
        }
        catch (Exception e)
        {
            Status = $"Could not clear the processed videos: {e.Message}";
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

    /// <summary>Whether going live picks up where the last stream left off, rather than at the top.</summary>
    [ObservableProperty]
    private bool _resume = true;

    partial void OnResumeChanged(bool value) => ShowResumePoint();

    /// <summary>The video the last stream left off at, when it is still in the queue.</summary>
    private PlayedVideo? ResumePoint => PlayHistory.Last is { } last && Videos.Any(video => video.Path == last.Video) ? last : null;

    /// <summary>Whether there is somewhere to pick up from.</summary>
    public bool CanResume => ResumePoint is not null;

    /// <summary>Where the next stream starts, like "Picks up with Intro at 12:34".</summary>
    public string ResumeText => ResumePoint is { } last
        ? Resume
            ? $"Picks up with {VideoNames.Of(last.Video)} at {LiveViewModel.FormatTime(last.Position)}"
            : $"Starts from the top; the last stream left off in {VideoNames.Of(last.Video)}"
        : "";

    /// <summary>The videos played most recently, newest first.</summary>
    public ObservableCollection<PlayedItemViewModel> RecentlyPlayed { get; } = [];

    public bool HasRecentlyPlayed => RecentlyPlayed.Count > 0;

    public string RecentlyPlayedSummary => $"Recently played ({RecentlyPlayed.Count})";

    /// <summary>Reads the play history again: after a stream, or when a new video went on air.</summary>
    public void ShowHistory()
    {
        RecentlyPlayed.Clear();
        foreach (var played in PlayHistory.Recent)
        {
            var item = new PlayedItemViewModel(played);
            RecentlyPlayed.Add(item);
            _ = item.LoadThumbnailAsync();
        }

        OnPropertyChanged(nameof(HasRecentlyPlayed));
        OnPropertyChanged(nameof(RecentlyPlayedSummary));
        ShowResumePoint();
    }

    /// <summary>Marks the row the next stream picks up at, and says so above the queue.</summary>
    private void ShowResumePoint()
    {
        var resume = Resume ? ResumePoint : null;
        foreach (var video in Videos)
            video.ResumeAt = video.Path == resume?.Video ? resume.Position : null;

        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(ResumeText));
    }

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

    /// <summary>New videos were converted ahead of time automatically; the live queue takes the copies.</summary>
    public event EventHandler<IReadOnlyList<(string Original, string Copy)>>? VideosConverted;

    /// <summary>A video was excluded; the live queue drops it too.</summary>
    public event EventHandler<string>? VideoExcluded;

    public bool NeedsKey => Destination is not StreamDestination.Local;

    /// <summary>Twitch's sign-in, title and categories.</summary>
    public TwitchViewModel Twitch { get; }

    /// <summary>Whether the Twitch options show: only when streaming to Twitch.</summary>
    public bool ShowsTwitch => Destination is StreamDestination.Twitch;

    /// <summary>Whether sources and videos show their Twitch categories.</summary>
    public bool ShowsCategories => ShowsTwitch && Twitch.ChangeCategory;

    /// <summary>
    /// Asks for a Twitch category: gets what it is for and whether "the fallback" is a choice; gives
    /// the choice, or null when cancelled.
    /// </summary>
    public Func<string, bool, Task<CategoryChoice?>>? PickCategory { get; set; }

    [RelayCommand]
    private async Task PickFallbackAsync()
    {
        if (PickCategory is { } pick && await pick("Twitch category for videos nothing else gives one", false) is { Category: { } category })
            Twitch.Fallback = category;
    }

    [RelayCommand]
    private async Task SetVideoCategoryAsync(VideoItemViewModel video)
    {
        if (PickCategory is not { } pick || await pick($"Twitch category for {video.Name}", true) is not { } choice)
            return;

        Twitch.VideoCategories[video.Path] = choice.Category;
        ShowCategory(video);
        Twitch.CategoriesChanged();
        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowCategory(VideoItemViewModel video) =>
        video.TwitchCategoryText = Twitch.VideoCategories.TryGetValue(video.Path, out var own)
            ? $"Twitch: {own?.Name ?? $"fallback ({Twitch.FallbackName})"}"
            : null;

    private readonly YouTubeGames _youTubeGames = new(new HttpClient { Timeout = TimeSpan.FromSeconds(15) });

    /// <summary>
    /// What Twitch is told about a video the stream plays: its name, its source, and when asked, its YouTube game.
    /// A converted copy stands for its original.
    /// </summary>
    public async Task<VideoInfo> DescribeAsync(string video, bool withGame, CancellationToken ct)
    {
        var (info, youTubeId) = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var original = OriginalOf(video);
            var source = Videos.FirstOrDefault(item => item.Path == original)?.Source;
            var streamed = VideoNames.YouTubeVideoOf(original);
            var name = streamed?.Title ?? (YtDlp.IsWebAddress(original) ? original : Path.GetFileNameWithoutExtension(VideoNames.Of(original)));
            var id = streamed?.Id ?? (source is { IsYouTube: true } ? VideoNames.YouTubeIdOf(original) : null);
            // Upload date: streamed videos know it, downloaded ones carry it in their file name
            // (channel downloads) or in the source's listing (playlist downloads, by id lookup).
            var created = streamed?.Uploaded
                ?? (id is not null ? VideoNames.YouTubeVideoById(id)?.Uploaded : null)
                ?? VideoNames.UploadedOf(original)
                ?? (YtDlp.IsWebAddress(original) ? null : File.GetCreationTimeUtc(original));
            return (new VideoInfo(original, name, source?.Key, source?.Name, CreationDate: created), id);
        });

        return withGame && youTubeId is not null ? info with { YouTubeGame = await _youTubeGames.GetAsync(youTubeId, ct) } : info;
    }

    /// <summary>Builds the engine settings from the current quality, volume and encoder choices.</summary>
    public LivestreamSettings? BuildSettings()
    {
        var choice = QualityChoice(out var problem);
        if (problem is not null)
        {
            Status = problem;
            return null;
        }

        var settings = new LivestreamSettings { Encoder = Encoder, VolumePercent = Volume };
        if (choice is { } quality)
        {
            settings.VideoBitrateKbps = quality.BitrateKbps;
            settings.Resolution = quality.Size;
            settings.FrameRate = quality.FrameRate;
        }
        return settings;
    }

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
        OnPropertyChanged(nameof(ShowsTwitch));
        OnPropertyChanged(nameof(ShowsCategories));
        OnPropertyChanged(nameof(GoLiveText));
        _ = LoadKeyAsync();
    }

    partial void OnStreamKeyChanged(string value)
    {
        if (_suppressKeySave)
            return;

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
    public Task AddSourceAsync(string folder, bool isEnabled = true, IEnumerable<string>? excluded = null, bool save = true,
        bool autoUpdate = true) =>
        AddAsync(new SourceViewModel(folder, isEnabled, excluded) { AutoUpdate = autoUpdate }, save);

    /// <summary>
    /// Adds a YouTube channel or playlist as a source, ticked unless saved otherwise. A downloaded one
    /// starts downloading what it doesn't have yet; a streamed one is read now and again later.
    /// </summary>
    public Task AddYouTubeSourceAsync(string url, YouTubeMode mode, string title, bool isEnabled = true, IEnumerable<string>? excluded = null,
        bool save = true, YouTubeTabs tabs = YouTubeTabs.Videos, bool autoUpdate = true) =>
        AddAsync(new SourceViewModel(url, mode, title, FindYtDlp() ?? new YtDlp(), DiskUsage.YouTubeFolder, isEnabled, excluded, tabs)
            { AutoUpdate = autoUpdate }, save);

    /// <summary>
    /// Adds a source and watches it for new videos; one already among the sources is left as it is.
    /// What it held last run joins the queue at once, and is brought up to date behind the scenes.
    /// </summary>
    private async Task AddAsync(SourceViewModel source, bool save)
    {
        if (Sources.Any(other => other.Key == source.Key))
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
            if (args.PropertyName is nameof(SourceViewModel.IsEnabled) or nameof(SourceViewModel.IsLoading))
                LoadingChanged();
            if (args.PropertyName is nameof(SourceViewModel.AutoUpdate))
            {
                SourcesChanged?.Invoke(this, EventArgs.Empty);
                if (source.AutoUpdate)
                    _ = UpdateSourceAsync(source); // Catches up on what it missed while off
            }
        };
        LoadingChanged();

        var cached = await source.LoadCachedAsync();
        if (cached)
            ShowVideos(source);
        source.StartWatching(() => Dispatcher.UIThread.Post(() => _ = ScanAsync(source)));

        // A downloaded source reads its link by itself once it starts.
        if (!cached)
            await ScanAsync(source);
        else if (source.AutoUpdate)
            _ = ScanAsync(source, readLink: source.IsStreamed);
        if (save)
            SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reads a source again now: its folder, or its YouTube link.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task UpdateSourceAsync(SourceViewModel source) => ScanAsync(source, readLink: true);

    /// <summary>Lists a source again and brings the playlist in line with it.</summary>
    private async Task ScanAsync(SourceViewModel source, bool readLink = false)
    {
        await source.RefreshAsync(readLink && source.IsYouTube);
        ShowVideos(source);
    }

    /// <summary>
    /// Brings the playlist in line with what a source holds: videos gone from it leave, and new ones
    /// join the end while the source is ticked. Runs on the UI thread in one go, so two scans can't
    /// both add the same video.
    /// </summary>
    private void ShowVideos(SourceViewModel source)
    {
        if (!Sources.Contains(source))
            return;

        ChangeManyVideos(() =>
        {
            var present = source.Videos.ToHashSet(StringComparer.Ordinal);
            var queued = new HashSet<string>(StringComparer.Ordinal);
            List<VideoItemViewModel>? gone = null;

            // One pass: find videos that left the source and collect the paths already queued.
            foreach (var video in Videos)
            {
                if (video.Source != source)
                    continue;
                if (!present.Contains(video.Path))
                    (gone ??= []).Add(video);
                else
                    queued.Add(video.Path);
            }

            if (gone is not null)
                foreach (var video in gone)
                    Videos.Remove(video);

            if (!source.IsEnabled)
                return;

            var added = new List<string>();
            var addedItems = new List<VideoItemViewModel>();
            foreach (var video in source.Videos)
            {
                if (queued.Contains(video) || source.Source.Excluded.Contains(video))
                    continue;
                var item = new VideoItemViewModel(video, source);
                Add(item);
                added.Add(video);
                addedItems.Add(item);
            }

            if (added.Count > 0)
            {
                VideosFound?.Invoke(this, added);
                // Processing ahead, new arrivals are converted in the background so they are ready
                // without a manual run; the live queue takes the copies when they are done.
                if (ConvertAhead)
                    _ = AutoConvertSafelyAsync(addedItems);
            }
        });

        ShowExcluded();
    }

    /// <summary>
    /// The videos of each unticked source, with the video each one followed, so ticking the source
    /// again puts them back where they were in the playlist rather than at its end.
    /// </summary>
    private readonly Dictionary<SourceViewModel, List<(VideoItemViewModel Video, VideoItemViewModel? After)>> _untickedVideos = [];

    private async Task ToggleSourceAsync(SourceViewModel source)
    {
        if (source.IsEnabled)
        {
            ChangeManyVideos(() => RestoreUnticked(source));
            await ScanAsync(source);
        }
        else
        {
            // Each video remembers the nearest video before it from another source.
            var hidden = new List<(VideoItemViewModel, VideoItemViewModel?)>();
            VideoItemViewModel? after = null;
            foreach (var video in Videos)
                if (video.Source == source)
                    hidden.Add((video, after));
                else
                    after = video;

            _untickedVideos[source] = hidden;
            ChangeManyVideos(() =>
            {
                foreach (var (video, _) in hidden)
                    Videos.Remove(video);
            });
        }

        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Puts an unticked source's videos back after the videos they followed, in their order. One whose
    /// neighbour has left the playlist goes to the end; one gone from the source or excluded meanwhile stays out.
    /// </summary>
    private void RestoreUnticked(SourceViewModel source)
    {
        if (!_untickedVideos.Remove(source, out var hidden))
            return;

        var listed = source.Videos.ToHashSet(StringComparer.Ordinal);
        VideoItemViewModel? previous = null;
        VideoItemViewModel? previousAnchor = null;
        foreach (var (video, after) in hidden)
        {
            if (!listed.Contains(video.Path) || source.Source.Excluded.Contains(video.Path))
                continue;

            // A run of videos after the same neighbour stays together, each after the one before it.
            var anchor = previous is not null && previousAnchor == after ? previous : after;
            var index = anchor is null ? 0 : Videos.IndexOf(anchor) is >= 0 and var at ? at + 1 : Videos.Count;
            Videos.Insert(index, video);
            previous = video;
            previousAnchor = after;
        }
    }

    /// <summary>Forgets a source: its videos leave the playlist and it is no longer watched.</summary>
    [RelayCommand]
    private async Task RemoveSourceAsync(SourceViewModel source)
    {
        var excluded = source.Source.Excluded.Count;
        var question = $"Remove {source.Name} from the sources? Its videos leave the queue"
            + (excluded > 0 ? $", and the {excluded} videos excluded from it are forgotten." : ".")
            + source.Mode switch
            {
                YouTubeMode.Stream => "",
                YouTubeMode.Download => $" The videos downloaded so far stay in {source.Folder}.",
                _ => " The folder and its videos stay on disk.",
            };
        if (Confirm is { } confirm && !await confirm(question, "Remove", true))
            return;

        if (!Sources.Remove(source))
            return;

        source.Dispose();
        SourceCache.Delete(source.Key);
        _untickedVideos.Remove(source);
        ChangeManyVideos(() =>
        {
            foreach (var video in Videos.Where(video => video.Source == source).ToList())
                Videos.Remove(video);
        });

        OnPropertyChanged(nameof(HasSources));
        LoadingChanged();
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
        ShowCategory(video);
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

    /// <summary>The queue's own video for a path the live queue plays, which may be a converted copy.</summary>
    public string OriginalOf(string path) => _copies.FirstOrDefault(copy => copy.Value == path).Key ?? path;

    /// <summary>Excludes the video the live queue plays from this path, which may be a converted copy.</summary>
    public void ExcludeVideo(string path)
    {
        if (Videos.FirstOrDefault(video => video.Path == OriginalOf(path)) is { } video)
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
        // Overlapping sources (a folder and its subfolder) list the same path; keep one entry per path.
        var known = ExcludedVideos.GroupBy(video => video.Path, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        ExcludedVideos.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in Sources)
            foreach (var path in source.Videos.Where(source.Source.Excluded.Contains))
            {
                if (!seen.Add(path))
                    continue;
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
        StampNumbers();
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

    [RelayCommand]
    private async Task GoLiveAsync()
    {
        Status = null;
        if (CanGoLive?.Invoke() is false)
            return;
        if (Videos.Count is 0)
        {
            Status = Sources.Count is 0 ? "Add a folder of videos or a YouTube channel, or drag videos in." : "Tick a source with videos in it, or drag some in.";
            return;
        }

        if (ConversionPending)
        {
            Status = "Process the videos first, or untick processing ahead of time.";
            return;
        }

        // Videos streamed from YouTube play through yt-dlp.
        YtDlp? ytDlp = null;
        if (HasStreamedVideos && (ytDlp = FindYtDlp()) is null)
        {
            Status = "Videos streamed from YouTube need yt-dlp. Add the YouTube source again to locate it.";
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

        var settings = BuildSettings();
        if (settings is null)
            return;

        // Converted ahead, the stream plays the copies; otherwise the originals.
        IReadOnlyList<string> videos = ConvertAhead
            ? [.. Videos.Select(video => _copies.GetValueOrDefault(video.Path, video.Path))]
            : [.. Videos.Select(video => video.Path)];

        var playlist = new Playlist();
        foreach (var video in videos)
            playlist.Add(video);

        // Converted ahead, the queue plays the copy of the video it left off in.
        var resume = Resume && ResumePoint is { } last
            ? new ResumePoint(_copies.GetValueOrDefault(last.Video, last.Video), last.Position)
            : null;

        GoLiveRequested?.Invoke(this, new GoLiveRequest(playlist, settings, Destination, StreamKey.Trim(), Converted: ConvertAhead, ytDlp, resume));
    }

    /// <summary>Cancels the running conversion.</summary>
    [RelayCommand]
    private void Cancel() => _converting?.Cancel();

    /// <summary>Converts the queued videos ahead of time, without starting the stream.</summary>
    [RelayCommand]
    private async Task ConvertAsync()
    {
        Status = null;
        if (IsBusy || Videos.Count is 0)
            return;

        var choice = QualityChoice(out var problem);
        if (problem is not null)
        {
            Status = problem;
            return;
        }
        if (choice is not { } quality)
        {
            Status = "Processing ahead needs a chosen quality; pick one or turn it off.";
            return;
        }

        _converting?.Cancel();
        var converting = new CancellationTokenSource();
        _converting = converting;

        // Waits for any background conversion of new arrivals to finish, so two never run at once.
        await _convertLock.WaitAsync();
        try
        {
            await ConvertAheadAsync(quality.BitrateKbps, quality.Size, quality.FrameRate, converting.Token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _convertLock.Release();
            IsBusy = false;
            ConversionProgress = -1;
            _converting = null;
            OnPropertyChanged(nameof(AllConverted));
            OnPropertyChanged(nameof(ConversionCountText));
            OnPropertyChanged(nameof(ConversionPending));
            _ = RefreshStorageAsync();
        }
    }

    /// <summary>
    /// Converts every video into the stream's format, showing progress in the playlist. The converted
    /// copies are remembered in <see cref="_copies"/>; videos that can't be converted are left out.
    /// </summary>
    private async Task ConvertAheadAsync(int bitrateKbps, VideoSize size, int frameRate, CancellationToken cancellationToken)
    {
        IsBusy = true;
        if (HasStreamedVideos)
        {
            Status = "Videos streamed straight from YouTube can't be processed ahead. Turn processing ahead off, or add the source as downloaded instead.";
            return;
        }

        var prepareFolder = PrepareFolder();
        if (Sources.Where(source => source.IsEnabled).Select(source => StreamConfig.GetPrepareFolderProblem(source.Folder, prepareFolder))
                .OfType<string>().FirstOrDefault() is { } problem)
        {
            Status = problem;
            return;
        }

        Directory.CreateDirectory(prepareFolder);
        var profile = new ConversionProfile(size, frameRate, bitrateKbps) { Encoder = Encoder };
        var qualitySuffix = QualitySuffix(size, frameRate, bitrateKbps);
        var copies = new Dictionary<string, string>(StringComparer.Ordinal);
        var failed = 0;

        for (var i = 0; i < Videos.Count; i++)
        {
            var item = Videos[i];
            var output = PreparedPath(prepareFolder, item, qualitySuffix);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            ConversionProgress = i * 100 / Videos.Count;

            try
            {
                item.State = VideoItemViewModel.PlayState.Converting;
                await VideoConvert.ConvertAsync(item.Path, output, profile, cancellationToken);
                item.State = VideoItemViewModel.PlayState.Ready;
                copies[item.Path] = output;
            }
            catch (InvalidOperationException)
            {
                item.State = VideoItemViewModel.PlayState.Failed;
                failed++;
            }
            catch (OperationCanceledException)
            {
                item.State = VideoItemViewModel.PlayState.Queued;
                // Keep the copies converted so far; the next run skips files already on disk.
                _copies = copies;
                OnPropertyChanged(nameof(AllConverted));
                OnPropertyChanged(nameof(ConversionCountText));
                OnPropertyChanged(nameof(ConversionPending));
                throw;
            }
        }

        ConversionProgress = 100;
        _copies = copies;
        OnPropertyChanged(nameof(AllConverted));
        OnPropertyChanged(nameof(ConversionCountText));
        OnPropertyChanged(nameof(ConversionPending));
        if (failed > 0)
            Status = $"{failed} of {Videos.Count} videos could not be processed; the stream leaves them out.";
    }

    /// <summary>
    /// Runs <see cref="AutoConvertNewVideosAsync"/> without letting a failure escape the
    /// fire-and-forget call: a background conversion that throws takes nothing else down.
    /// </summary>
    private async Task AutoConvertSafelyAsync(List<VideoItemViewModel> items)
    {
        try
        {
            await AutoConvertNewVideosAsync(items);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = $"Could not process new videos: {e.Message}";
        }
    }

    /// <summary>
    /// Converts newly arrived videos ahead of time, when processing ahead is on, so they are ready
    /// without a manual run. Runs in the background; a conversion already going picks them up
    /// instead, since it works through the whole playlist.
    /// </summary>
    private async Task AutoConvertNewVideosAsync(List<VideoItemViewModel> items)
    {
        if (!ConvertAhead || HasStreamedVideos)
            return;

        // Non-blocking: a conversion already running (manual or automatic) covers these videos too.
        if (!await _convertLock.WaitAsync(0))
            return;

        try
        {
            var choice = QualityChoice(out _);
            if (choice is not { } quality)
                return;

            var prepareFolder = PrepareFolder();
            var qualitySuffix = QualitySuffix(quality.Size, quality.FrameRate, quality.BitrateKbps);
            var profile = new ConversionProfile(quality.Size, quality.FrameRate, quality.BitrateKbps) { Encoder = Encoder };
            var converted = new List<(string Original, string Copy)>();

            foreach (var item in items)
            {
                // A manual run may have converted this one while we waited for the lock.
                if (_copies.ContainsKey(item.Path))
                    continue;

                var output = PreparedPath(prepareFolder, item, qualitySuffix);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                try
                {
                    item.State = VideoItemViewModel.PlayState.Converting;
                    await VideoConvert.ConvertAsync(item.Path, output, profile, CancellationToken.None);
                    item.State = VideoItemViewModel.PlayState.Ready;
                    _copies[item.Path] = output;
                    converted.Add((item.Path, output));
                }
                catch (InvalidOperationException)
                {
                    item.State = VideoItemViewModel.PlayState.Failed;
                }
            }

            if (converted.Count > 0)
            {
                OnPropertyChanged(nameof(AllConverted));
                OnPropertyChanged(nameof(ConversionCountText));
                OnPropertyChanged(nameof(ConversionPending));
                VideosConverted?.Invoke(this, converted);
            }
        }
        finally
        {
            _convertLock.Release();
        }
    }

    /// <summary>Videos are converted into Streamit's data folder, where they survive restarts.</summary>
    private static string PrepareFolder() => DiskUsage.PreparedFolder;

    /// <summary>A short folder name for the quality a conversion was made at, so changing the
    /// resolution, frame rate or bitrate lands in a fresh folder rather than reusing stale copies.</summary>
    private static string QualitySuffix(VideoSize size, int frameRate, int bitrateKbps) =>
        $"{size.Width}x{size.Height}-{frameRate}fps-{bitrateKbps}k";

    /// <summary>
    /// Where one video's converted copy goes inside the prepare folder: each source in a folder of its
    /// own, named after it and told apart by its path, with a subfolder for the quality converted at,
    /// keeping its videos' places in it. Videos dropped in on their own are converted under their own name.
    /// </summary>
    private static string PreparedPath(string prepareFolder, VideoItemViewModel video, string qualitySuffix)
    {
        if (video.Source is not { Folder: { } folder } source)
            return Path.ChangeExtension(Path.Combine(prepareFolder, qualitySuffix, Path.GetFileName(video.Path)), ".mp4");

        // A YouTube title can hold characters a folder name can't.
        var name = string.Concat(source.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..8].ToLowerInvariant();
        return VideoConvert.GetPreparedPath(folder, Path.Combine(prepareFolder, $"{name}-{id}", qualitySuffix), video.Path);
    }

    private async Task LoadKeyAsync()
    {
        try
        {
            // Going through the property would trigger OnStreamKeyChanged, which schedules a
            // save of the just-loaded value — wiping a key that failed to load with an empty one.
            _suppressKeySave = true;
            StreamKey = await _keychain.GetAsync(Destination.ToString()) ?? "";
        }
        catch (Exception)
        {
            // A key that can't be read is just left empty.
        }
        finally
        {
            _suppressKeySave = false;
        }
    }

    private async Task SaveKeyLaterAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(500, cancellationToken);
            await _keychain.SetAsync(Destination.ToString(), StreamKey, cancellationToken);
            KeychainProblem = _keychain.Problem;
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
