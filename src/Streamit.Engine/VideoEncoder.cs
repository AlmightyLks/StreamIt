using CliWrap;

namespace Streamit.Engine;

/// <summary>
/// An ffmpeg video encoder to re-encode with: the CPU's x264, or the GPU's hardware encoder when
/// the machine has one. Every encoder makes the same kind of stream: H.264 at a constant bitrate,
/// with a keyframe every 2 seconds, as Twitch and YouTube ask for.
/// </summary>
public sealed record VideoEncoder(string Name)
{
    /// <summary>The CPU encoder, which every ffmpeg build has.</summary>
    public static readonly VideoEncoder Software = new("libx264");

    // The hardware encoders to try, in the order they are preferred. A machine usually has one GPU,
    // so one of them works and the rest fail their test encode.
    internal static readonly VideoEncoder[] Hardware =
    [
        new("h264_nvenc"),        // NVIDIA, on every system
        new("h264_qsv"),          // Intel Quick Sync, mostly Windows
        new("h264_vaapi"),        // Intel and AMD, on Linux
        new("h264_amf"),          // AMD, on Windows
        new("h264_videotoolbox"), // Apple silicon and Macs
    ];

    /// <summary>
    /// The first hardware encoder that works on this machine, or <see cref="Software"/> when none
    /// does. Each is tried with a short test encode, so a GPU without a working driver counts as
    /// missing.
    /// </summary>
    public static Task<VideoEncoder> DetectAsync(CancellationToken ct = default) =>
        DetectAsync((encoder, token) => WorksAsync(encoder, token), ct);

    internal static async Task<VideoEncoder> DetectAsync(Func<VideoEncoder, CancellationToken, Task<bool>> probe, CancellationToken ct)
    {
        foreach (var candidate in Hardware)
            if (await probe(candidate, ct))
                return candidate;

        return Software;
    }

    /// <summary>What it is, in words, for logs.</summary>
    public override string ToString() => Name switch
    {
        "libx264" => "the CPU (x264)",
        "h264_nvenc" => "NVIDIA NVENC",
        "h264_qsv" => "Intel Quick Sync",
        "h264_vaapi" => "VAAPI",
        "h264_amf" => "AMD AMF",
        "h264_videotoolbox" => "VideoToolbox",
        _ => Name,
    };

    /// <summary>
    /// Whether ffmpeg can encode with this encoder on this machine, tried on a short test clip.
    /// When ffmpeg itself can't run, no encoder can, so that counts as missing too.
    /// </summary>
    internal static async Task<bool> WorksAsync(VideoEncoder encoder, CancellationToken ct, string ffmpeg = "ffmpeg")
    {
        try
        {
            var result = await Cli.Wrap(ffmpeg)
                .WithArguments([
                    "-hide_banner",                                       // Skip the version banner
                    "-loglevel", "error",                                 // Only log errors
                    .. encoder.GetGlobalArguments(),                      // The GPU device, when the encoder needs one
                    "-f", "lavfi",                                        // The test clip is made up, not read from a file
                    "-i", "testsrc2=duration=0.1:size=256x144:rate=30",   // A tiny clip, over in a blink
                    .. encoder.GetFilterArguments(null, null),            // Upload to the GPU, when the encoder needs it
                    .. encoder.GetEncodeArguments(1000),                  // The encoder itself
                    "-f", "null",                                         // Throw the result away
                    "-",                                                  // Output to nowhere
                ])
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(ct);

            return result.ExitCode == 0;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Arguments that set the encoder's hardware device up, before the input. Only the encoders
    /// that take frames through a named device need them.
    /// </summary>
    internal IEnumerable<string> GetGlobalArguments() => Name == "h264_vaapi"
        ?
        [
            "-init_hw_device", "vaapi=va:/dev/dri/renderD128", // Open the first GPU's render node
            "-filter_hw_device", "va",                         // The filters upload frames through it
        ]
        : [];

    /// <summary>
    /// Encodes H.264 at a constant bitrate with a keyframe every 2 seconds, as Twitch and YouTube
    /// ask for. The same arguments convert videos ahead of time, so a converted video looks like a
    /// re-encoded stream.
    /// </summary>
    internal IEnumerable<string> GetEncodeArguments(int kbps) => Name switch
    {
        "libx264" =>
        [
            "-c:v", "libx264",                              // Re-encode as H.264
            "-preset", "veryfast",                          // Trade a little quality for low CPU use
            "-pix_fmt", "yuv420p",                          // Colour format every player supports
            ..RateControl(kbps),
            "-x264-params", "nal-hrd=cbr:force-cfr=1",      // True constant bitrate, padding calm scenes
        ],
        "h264_nvenc" =>
        [
            "-c:v", "h264_nvenc",                           // Re-encode as H.264 on the GPU
            "-preset", "p4",                                // Middle preset: decent quality without much GPU time
            "-pix_fmt", "yuv420p",                          // Colour format every player supports
            "-rc", "cbr",                                   // True constant bitrate, padding calm scenes
            "-forced-idr", "1",                             // Forced keyframes are IDRs, so viewers can join on any
            ..RateControl(kbps),
        ],
        "h264_qsv" =>
        [
            "-c:v", "h264_qsv",                             // Re-encode as H.264 on the GPU
            "-preset", "veryfast",                          // Trade a little quality for speed
            "-pix_fmt", "yuv420p",                          // Colour format every player supports
            ..RateControl(kbps),                            // A target with min, max and buffer on it is CBR for Quick Sync
        ],
        "h264_vaapi" =>
        [
            "-c:v", "h264_vaapi",                           // Re-encode as H.264 on the GPU
            "-rc_mode", "CBR",                              // True constant bitrate, padding calm scenes
            ..RateControl(kbps),
        ],
        "h264_amf" =>
        [
            "-c:v", "h264_amf",                             // Re-encode as H.264 on the GPU
            "-usage", "transcoding",                        // Tuned for a stream, not a recording
            "-pix_fmt", "yuv420p",                          // Colour format every player supports
            "-rc", "cbr",                                   // True constant bitrate, padding calm scenes
            ..RateControl(kbps),
        ],
        "h264_videotoolbox" =>
        [
            "-c:v", "h264_videotoolbox",                    // Re-encode as H.264 on the GPU
            "-pix_fmt", "yuv420p",                          // Colour format every player supports
            "-realtime", "1",                               // Keep up with the stream instead of racing ahead
            ..RateControl(kbps),                            // VideoToolbox takes the target and cap, and ignores the buffer
        ],
        _ => throw new NotSupportedException($"Unknown video encoder {Name}."),
    };

    /// <summary>
    /// The filters that make every video one size and frame rate, then upload the frames to the GPU
    /// when the encoder needs them there.
    /// </summary>
    internal IEnumerable<string> GetFilterArguments(VideoSize? resolution, int? frameRate, int? zmqPort = null)
    {
        var filters = new List<string>();

        if (zmqPort is { } port && resolution is { Width: var w, Height: var h })
        {
            // Runtime-capable: scale with explicit dimensions, ZMQ for live changes.
            // Note: stretches instead of preserving aspect ratio, since pad doesn't support commands.
            // The ZMQ bind address needs its colons escaped for the ffmpeg filter parser: each : becomes \\:.
            filters.Add($"zmq=b=tcp\\\\:\\\\//127.0.0.1\\\\:{port}");
            filters.Add($"scale=w={w}:h={h}");
            filters.Add("setsar=1");
        }
        else if (resolution is { Width: var w2, Height: var h2 })
        {
            filters.Add($"scale={w2}:{h2}:force_original_aspect_ratio=decrease:force_divisible_by=2"); // Fit inside, keeping the shape
            filters.Add($"pad={w2}:{h2}:(ow-iw)/2:(oh-ih)/2");     // Centre it, with black bars around
            filters.Add("setsar=1");                             // Square pixels
        }

        if (frameRate is { } fps)
            filters.Add($"fps={fps}"); // Drop or repeat frames to match

        if (Name == "h264_vaapi")
        {
            filters.Add("format=nv12");
            filters.Add("hwupload"); // The GPU takes NV12 frames, uploaded to it
        }

        return filters.Count == 0 ? [] : ["-vf", string.Join(',', filters)];
    }

    // The rate control every platform asks for: one target, never above or below it, a rate-control
    // window of 1 second so the rate stays steady, and a keyframe every 2 seconds as YouTube asks.
    private static IEnumerable<string> RateControl(int kbps) =>
    [
        "-b:v", $"{kbps}k",                                 // Target bitrate
        "-minrate", $"{kbps}k",                             // Never go below it
        "-maxrate", $"{kbps}k",                             // Never go above it
        "-bufsize", $"{kbps}k",                             // Rate-control window of 1 second
        "-force_key_frames", "expr:gte(t,n_forced*2)",      // Keyframe every 2 seconds
    ];
}
