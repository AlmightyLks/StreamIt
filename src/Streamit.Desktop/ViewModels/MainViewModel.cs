using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Serilog;
using Serilog.Events;
using Streamit.Desktop.Services;
using Streamit.Engine;
using Streamit.Engine.Destinations;

namespace Streamit.Desktop.ViewModels;

/// <summary>
/// The app as a whole: the setup view before the stream, the live view while it runs, and the
/// stream itself between them.
/// </summary>
public partial class MainViewModel : ViewModelBase
{
    private static readonly string LogFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "streamit", "logs");

    private readonly Keychain _keychain = new();
    private readonly ILogger _log;
    private CancellationTokenSource? _streamCancellation;
    private Task? _streamTask;

    public MainViewModel()
    {
        Directory.CreateDirectory(LogFolder);
        _log = CreateLog();

        Setup = new SetupViewModel(_keychain);
        Setup.GoLiveRequested += (_, request) => _ = GoLiveAsync(request);
        Live.StopRequested += (_, _) => _ = StopAsync();

        _ = DetectEncoderAsync();
    }

    public SetupViewModel Setup { get; }

    public LiveViewModel Live { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSetup))]
    private bool _isLive;

    public bool IsSetup => !IsLive;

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
        try
        {
            LivestreamDestination destination = request.Destination switch
            {
                StreamDestination.YouTube => new YouTubeDestination(request.StreamKey),
                StreamDestination.Twitch => new TwitchDestination(request.StreamKey),
                _ => new LocalDestination(),
            };

            var livestream = new Livestream
            {
                Source = request.Playlist,
                Destination = destination,
                Settings = request.Settings,
                Log = WriteEntry,
            };

            Live.Attach(livestream, request.Playlist, Name(request.Destination), request.Destination is StreamDestination.Twitch);
            _streamCancellation = new CancellationTokenSource();
            _streamTask = livestream.StartAsync(_streamCancellation.Token);
            IsLive = true;
            _log.Information("Streaming {Videos} videos to {Destination}", request.Playlist.Count, destination.ToString());
        }
        catch (Exception e)
        {
            // Redacted as a whole: a failure to start ffmpeg can name the stream key.
            Setup.Status = request.Destination is StreamDestination.Local ? e.Message : Redact(e.Message, request.StreamKey);
            _log.Error("Could not go live: {Error}", Redact(e.ToString(), request.StreamKey));
        }
    }

    private async Task StopAsync()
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
        Live.Detach();
        IsLive = false;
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

    private static ILogger CreateLog() => new LoggerConfiguration()
        .WriteTo.File(
            Path.Combine(LogFolder, "streamit-desktop-.log"),
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} {Level:u3} {Message:lj}{NewLine}",
            formatProvider: CultureInfo.InvariantCulture,
            rollingInterval: RollingInterval.Day,
            rollOnFileSizeLimit: true,
            fileSizeLimitBytes: 10 * 1024 * 1024,
            retainedFileCountLimit: 14)
        .CreateLogger();
}
