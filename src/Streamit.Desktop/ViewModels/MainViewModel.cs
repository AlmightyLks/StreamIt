using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Serilog;
using Serilog.Events;
using Streamit.Desktop.Services;
using Streamit.Engine;
using Streamit.Engine.Destinations;
using Streamit.Engine.Twitch;

namespace Streamit.Desktop.ViewModels;

/// <summary>
/// The app as a whole: the setup view before the stream, the live view while it runs, and the
/// stream itself between them.
/// </summary>
public partial class MainViewModel : ViewModelBase
{
    private static readonly string LogFolder = DiskUsage.LogsFolder;

    private readonly Keychain _keychain = new();
    private ILogger _log = Serilog.Core.Logger.None;
    private CancellationTokenSource? _streamCancellation;
    private CancellationTokenSource? _statusClear;
    private Task? _streamTask;
    private Livestream? _livestream;
    private bool _streamingCopies;
    private TwitchChannelUpdater? _twitch;

    public MainViewModel(AppSettings? settings = null)
    {
        // The named profiles, and the Twitch sign-in store for exports that include secrets.
        var profileStore = ProfileStore.Load();
        var twitchStore = new TwitchKeychainStore(_keychain);

        Setup = new SetupViewModel(_keychain, settings)
        {
            Profiles = profileStore,
            TwitchSignInStore = twitchStore,
        };
        Setup.LoadProfiles();
        SetLoggingEnabled(Setup.LoggingEnabled);
        Setup.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SetupViewModel.LoggingEnabled))
                SetLoggingEnabled(Setup.LoggingEnabled);
        };
        Live.Setup = Setup;
        Setup.GoLiveRequested += (_, request) => _ = GoLiveAsync(request);
        Setup.CanClearPrepared = () => !IsLive;
        Setup.CanGoLive = () => !IsLive;
        Live.StopRequested += (_, _) => _ = StopAsync();

        // While live, volume and resolution changes apply at runtime via the engine.
        // Frame rate and bitrate changes are stored but only apply on the next stream start.
        Setup.PropertyChanged += (_, args) =>
        {
            if (!IsLive || _livestream is null)
                return;

            if (args.PropertyName == nameof(SetupViewModel.Volume))
            {
                _livestream.SetVolume(Setup.Volume);
                return;
            }

            if (args.PropertyName is nameof(SetupViewModel.Preset) or nameof(SetupViewModel.SelectedResolution)
                or nameof(SetupViewModel.WidthText) or nameof(SetupViewModel.HeightText))
            {
                if (Setup.BuildSettings() is { } settings)
                {
                    // Switching between copy and re-encode changes the filter chain fundamentally;
                    // only a restart can add or remove the ZMQ/scale filters. Within re-encode,
                    // resolution changes go through ZMQ without a restart.
                    var wasCopying = _livestream.Settings.VideoBitrateKbps is null;
                    var isCopying = settings.VideoBitrateKbps is null;
                    _livestream.Settings = settings;
                    if (wasCopying != isCopying)
                        _livestream.RequestRestart();
                    else
                        _livestream.SetResolution(settings.Resolution);
                }
                return;
            }

            if (args.PropertyName is nameof(SetupViewModel.FrameRate) or nameof(SetupViewModel.BitrateText))
            {
                // These need a restart; store the settings and tell the user they apply on next start.
                // BuildSettings sets Status to a validation error and returns null on invalid input;
                // only show the hint when the input is valid.
                if (Setup.BuildSettings() is not { } settings)
                    return;
                _livestream.Settings = settings;
                Setup.Status = "Frame rate and bitrate changes apply on the next stream start.";
                _statusClear?.Cancel();
                _statusClear?.Dispose();
                _statusClear = new CancellationTokenSource();
                var token = _statusClear.Token;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(3000, token);
                        await Dispatcher.UIThread.InvokeAsync(() => Setup.Status = null);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                });
                return;
            }
        };

        // The live queue follows the sources: new videos join it, and excluding works from either page.
        // A stream of converted copies takes the copies once they are converted in the background.
        Setup.VideosFound += (_, videos) =>
        {
            if (IsLive && !_streamingCopies)
                foreach (var video in videos)
                    Live.Add(video);
        };
        Setup.VideosConverted += (_, copies) =>
        {
            if (IsLive && _streamingCopies)
                foreach (var (_, copy) in copies)
                    Live.Add(copy);
        };
        Setup.VideoExcluded += (_, video) => Live.RemoveFromQueue(video);
        Live.ExcludeRequested += (_, video) => Setup.ExcludeVideo(video);
        Live.OriginalOf = Setup.OriginalOf;
        PlayHistory.Changed += Setup.ShowHistory;
        Setup.Twitch.Changed += (_, _) => _twitch?.SettingsChanged(Setup.Twitch.Settings());

        _ = DetectEncoderAsync();
    }

    public SetupViewModel Setup { get; }

    public LiveViewModel Live { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsStatusStrip))]
    private bool _isLive;

    /// <summary>The strip along the bottom keeps the stream in sight from the setup page; the live page shows it all already.</summary>
    public bool ShowsStatusStrip => IsLive;

    /// <summary>Which GPU or CPU encoder the machine has, detected once at start-up.</summary>
    private async Task DetectEncoderAsync()
    {
        try
        {
            Setup.Encoder = await VideoEncoder.DetectAsync();
            _log.Information("Encoding video with {Encoder}", Setup.Encoder);
        }
        catch (Exception e)
        {
            Setup.Encoder = VideoEncoder.Software;
            _log.Warning("Could not detect a hardware encoder: {Error}", e.Message);
        }
    }

    private async Task GoLiveAsync(GoLiveRequest request)
    {
        if (IsLive)
            return;

        try
        {
            LivestreamDestination destination = request.Destination switch
            {
                StreamDestination.YouTube => new YouTubeDestination(request.StreamKey),
                StreamDestination.Twitch => new TwitchDestination(request.StreamKey),
                _ => new LocalDestination(),
            };

            _livestream = new Livestream
            {
                Source = request.Playlist,
                Destination = destination,
                Settings = request.Settings,
                Log = WriteEntry,
                YtDlp = request.YtDlp,
            };

            Live.Attach(_livestream, request.Playlist, Name(request.Destination), request.Destination is StreamDestination.Twitch);
            if (request.Destination is StreamDestination.Twitch && Setup.Twitch is { Auth: { } auth, Client: { } client })
            {
                // Started even with nothing to follow, so turning the title or category on while live takes effect.
                _twitch = new TwitchChannelUpdater(auth, client, Setup.Twitch.Settings(), Setup.DescribeAsync, WriteEntry,
                    signInHint: "Sign in on the setup page.");
                _livestream.OnAirChanged += _twitch.OnAir;
                Live.Twitch = _twitch;
            }
            _streamCancellation = new CancellationTokenSource();
            _streamTask = _livestream.StartAsync(request.Resume, _streamCancellation.Token);
            _streamingCopies = request.Converted;
            IsLive = true;
            Setup.IsLive = true;
            _ = WatchForEndAsync(_streamTask);
            _log.Information("Streaming {Videos} videos to {Destination}", request.Playlist.Count, destination.ToString());
        }
        catch (Exception e)
        {
            // Redacted as a whole: a failure to start ffmpeg can name the stream key.
            Setup.Status = request.Destination is StreamDestination.Local ? e.Message : Redact(e.Message, request.StreamKey);
            _log.Error("Could not go live: {Error}", Redact(e.ToString(), request.StreamKey));
        }
    }

    /// <summary>Goes back to the setup view, saying why, when the stream ends without being stopped.</summary>
    private async Task WatchForEndAsync(Task stream)
    {
        await Task.WhenAny(stream);
        if (stream != _streamTask || _streamCancellation is not { IsCancellationRequested: false })
            return;

        await StopAsync();
        Setup.Status = stream.IsFaulted
            ? "The stream stopped because of an error; the log says more."
            : "The stream ended: none of the videos could be played.";
    }

    /// <summary>Stops the stream and goes back to the setup view.</summary>
    public async Task StopAsync()
    {
        if (_streamCancellation is { } cancellation)
        {
            await cancellation.CancelAsync();
            if (_streamTask is { } task)
                try
                {
                    await task;
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception e)
                {
                    _log.Error("The stream stopped unexpectedly: {Error}", e.ToString());
                }
        }

        _streamCancellation = null;
        _streamTask = null;
        _statusClear?.Cancel();
        _statusClear?.Dispose();
        _statusClear = null;
        _livestream = null;
        if (_twitch is { } twitch)
        {
            _twitch = null;
            await twitch.DisposeAsync();
        }
        Live.Detach();
        PlayHistory.Save();
        Setup.ShowHistory();
        IsLive = false;
        Setup.IsLive = false;
        _log.Information("Stopped.");
    }

    private void WriteEntry(LogEntry entry) => _log.Write(entry.Severity switch
    {
        LogSeverity.Error => LogEventLevel.Error,
        LogSeverity.Warning => LogEventLevel.Warning,
        _ => LogEventLevel.Information,
    }, entry.Template, entry.Values);

    private static string Name(StreamDestination destination) => destination switch
    {
        StreamDestination.YouTube => "YouTube",
        StreamDestination.Twitch => "Twitch",
        _ => "a local UDP stream",
    };

    private static string Redact(string text, string key) =>
        key.Length is 0 ? text : text.Replace(key, "****", StringComparison.Ordinal);

    /// <summary>Turns file logging on or off, swapping the logger; the old one is disposed.</summary>
    private void SetLoggingEnabled(bool enabled)
    {
        var previous = _log;
        if (enabled)
        {
            Directory.CreateDirectory(LogFolder);
            _log = CreateLog();
        }
        else
        {
            _log = Serilog.Core.Logger.None;
        }
        (previous as IDisposable)?.Dispose();
    }

    private static ILogger CreateLog() => new LoggerConfiguration()
        .WriteTo.File(
            Path.Combine(LogFolder, "streamit-desktop-.log"),
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} {Level:u3} {Message:lj}{NewLine}",
            formatProvider: CultureInfo.InvariantCulture,
            rollingInterval: RollingInterval.Day,
            fileSizeLimitBytes: 1024 * 1024 * 1024,
            rollOnFileSizeLimit: false,
            retainedFileCountLimit: 7)
        .CreateLogger();
}
