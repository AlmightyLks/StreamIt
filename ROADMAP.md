# Streamit roadmap

Streamit loops a pool of videos as a 24/7 stream on Twitch or YouTube, without the streamer dealing with encoder settings. It comes as a desktop app (GUI) and a server command (`streamit`, CLI) that share one engine.

Everything we write is C#, published with Native AOT and full trimming. `ffmpeg` and `ffprobe` do the video work as separate programs.

**Next up:** the real run of Milestone 5 on a Twitch channel, then the rest of Milestone 3.

## Milestone 0: Project setup

- [x] Solution with `Streamit.Engine`, `Streamit.Cli` and `Streamit.Desktop`
- [x] Empty CLI and desktop app publish with AOT without warnings on Linux
- [x] `Streamit.Tests` with MSTest, Shouldly and code coverage (100% of engine lines)
- [x] Fast test suite, so it can run on every change (about 6 seconds for all tests). Keep it this fast as tests are added.
  - Streaming tests run at 8x speed, through an internal read rate that only tests change; the app always streams at 1x
  - Tests stop as soon as the output has what they check, not after a fixed time, with a 30-second cap so a broken stream fails instead of hanging
  - Only the speed test runs in real time
  - The test file destination writes every packet at once, like a network destination; otherwise `ffmpeg` writes files in 256 KB blocks and short tests see nothing
- [x] CI on Windows and Linux runners (Native AOT builds on the target system)
  - Tests run on both systems, with each system's own `ffmpeg` (Ubuntu ships an older one than Arch), which has already caught differences between builds
  - macOS moved to the first release, see Milestone 6

## Milestone 1: Prove continuous playback

- [x] Feed several files into one long-running `ffmpeg` stream, switching files without a reconnect
- [x] Local test output over UDP, playable in VLC
- [x] RTMP destination, with presets for YouTube and Twitch
  - YouTube over encrypted RTMPS (`rtmps://a.rtmps.youtube.com:443/live2`)
  - Twitch to the nearest ingest server (`rtmp://live.twitch.tv/app`), over plain RTMP: Twitch documents no encrypted address
  - The stream key is masked as `****` in every log line, since `ffmpeg` prints the full address on errors, and destinations print without it
- [x] Pacing on one clock, in the sender
  - Before, each file paced itself and started with a burst, so the stream ran ahead by about half a second per file switch (1.5x speed with short files)
  - Feeders now fill the pipe as fast as it takes; the sender sends at real time
- [x] Each file placed by its real timestamps, per stream
  - Decoding can start before zero (B-frames, audio priming) and audio can end past the container's length, so placing files by length made them overlap ("Non-monotonic DTS")
  - The next file starts as early as possible without any of its streams overlapping the previous file's
  - Short files (up to 30 seconds) are read in full; long ones only at their start and end, in two separate `ffprobe` calls, because several ranges in one call aren't read on Windows
- [x] Stream quality tests
  - Integrity: every frame arrives unchanged and in order, compared by checksum
  - Consistency: audio and video stay continuous and together; re-encoded output has one size, a keyframe every 2 seconds, and the set bitrate even on a still picture
  - Speed: stream time advances at real-time speed across file switches, measured as a line fitted through about 20 samples so single-sample jitter can't make it flaky
- [x] Test on real Twitch and YouTube streams
  - First tests ran on both, before the pacing, timestamp and bitrate fixes: YouTube reported poor stream health, and Twitch was stable but flagged the bitrate as too high
  - Both work with the fixes

**Done when:** transitions don't disconnect or desync over many loops. If this fails, the fallback is re-encoding live, which costs much more CPU or GPU.

Locally this works: timestamps stay continuous across switches and loops. Without re-encoding, every file must share the same codec, resolution and frame rate, YouTube needs a keyframe at least every 4 seconds, and Twitch caps most channels at about 6000 kbit/s; files that break this make the platforms report poor stream health.

## Milestone 2: Engine

- [x] Read each file's length with `ffprobe` and skip files that can't be read
- [x] Keep playing when one file fails
- [x] Optional video bitrate, re-encoded live at a constant bitrate (CBR)
  - Twitch and YouTube both ask for CBR, and their stream health checks expect it
  - A capped bitrate dropped to a fraction of the target on calm scenes (0.4 of 6 Mbit/s on a still picture); CBR pads them instead
  - Downside: upload stays at the full rate even for still pictures (about 2 TB a month at 6 Mbit/s)
  - Keyframe every 2 seconds, rate-control window of 1 second
- [x] Fixed output resolution and frame rate when converting (`--resolution 1920x1080`, `--fps 30`)
  - Every video is scaled to fit, keeping its shape, with black bars where it doesn't fill the picture
  - Frames are dropped or repeated to hold one steady rate, for a mix of 30 and 60 fps files
  - Defaults of 1080p30 at 6 Mbps, where the options and config file leave it out
- [x] Check each file's format with `ffprobe`, and warn about files the platforms won't take as they are
  - Keyframes over 4 seconds apart, a different resolution, a bitrate over Twitch's cap
  - Only when the files' own video is sent unchanged; converting fixes all three
- [x] Convert to H.264 and AAC, 1080p30, 6 Mbps, keyframe every 2 seconds
  - Just in time by default: the sender re-encodes each video as it plays, which costs CPU while streaming but no disk or extra memory
  - Ahead of time with `--prepare <folder>`: every video is converted into the folder first (same format the just-in-time conversion makes), and the converted copies are sent unchanged, so nothing has to re-encode while live
  - The profile picks the size, frame rate and bitrate (720p for slower uploads); a folder prepared on a strong PC can stream from a small VPS
  - `prepareFolder` in the config file too; it must not hold the video folder or sit inside it
- [x] Hardware encoding when available
  - At start-up, each hardware encoder is tried on a short test encode, and the first that works is used for both the just-in-time re-encode and `--prepare`: NVIDIA NVENC, Intel Quick Sync, VAAPI, AMD AMF, Apple VideoToolbox
  - A GPU whose driver doesn't work counts as missing, and the CPU's x264 is always there as the fallback
  - Every encoder makes the same kind of stream: H.264 at a constant bitrate with a keyframe every 2 seconds, as Twitch and YouTube ask for
- [x] Cache converted files
  - Existing outputs are left as they are, so a run picks up where the last one stopped
  - A conversion writes to a `.part` file and moves it into place, so an interrupted run can't leave a broken file cached
- [x] Folder source: every video file (`.mp4`, `.mkv`, `.mov`, `.webm` and other common formats), in name order, looping forever
- [x] Playlist that can change while live, with shuffle
  - Videos are asked for one at a time as the previous one ends, so an add, remove, reorder or shuffle applies from the next video on
  - Add, remove and reorder queued videos without stopping the stream
  - The folder source still takes its snapshot per pass; the playlist is for live editing
  - The engine part; the controls come with the desktop app (Milestone 4), not the CLI
- [x] Watchdog that restarts a stopped or stalled stream, waiting a fixed 2 seconds between attempts
  - A failure is the sender `ffmpeg` exiting, or the stream time not moving for 15 seconds, read from `ffmpeg`'s progress output
  - Fixed 2-second wait between retries; it retries forever, as a 24/7 stream should
  - Resumes the video that was on air, at the keyframe before where it stopped, so little is repeated and long videos don't start over
  - A wrong stream key is retried too: it looks the same as a temporary outage on the platform's side
- [x] Observability of stream quality, read live while streaming
  - Packets dropped, bitrate, frame rate and resolution of what is actually sent
  - CPU and RAM use of Streamit and its `ffmpeg` processes
  - Read from `ffmpeg`'s progress output and the system, so the numbers are what leaves the machine, not the settings
  - Resolution is the set output size when converting, or the first video's own probed size when sending unchanged
  - Exposed as `Livestream.GetStatistics()`, for the CLI's `status` (Milestone 3) and the desktop app's live view (Milestone 4)
- [x] Proper logging with Serilog
  - Log events with levels and named values (`Video`, `Offset`, `Delay` …), instead of plain console lines
  - The engine reports them through one hook and doesn't depend on Serilog; the CLI sets Serilog up, and the desktop app will with Milestone 4
  - Console output, plus log files in the user's data folder (`~/.local/share/streamit/logs` on Linux, `%LOCALAPPDATA%\streamit\logs` on Windows) or `--log-folder`
  - A new file each day or at 10 MB, keeping the newest 14, so a 24/7 stream's history survives restarts without filling the disk
  - Stream keys stay masked in every log event, including an unexpected crash

**Done when:** the stream survives a dropped network connection.

`ffmpeg` processes are tied to Streamit only through pipes, so they exit with it however it stops, even when it is killed hard (checked by hand on Linux).

## Milestone 3: Server CLI

- [x] Early CLI for testing: video folder, `--port`, `--bitrate`, Ctrl+C to stop
- [x] Stream key from an option or an environment variable
  - `--youtube-key` or `STREAMIT_YOUTUBE_KEY`, `--twitch-key` or `STREAMIT_TWITCH_KEY`
  - An option wins over the environment; a key for both platforms stops with an error instead of guessing
  - Variables are read when streaming starts, not as default values, so `--help` never prints a key
- [x] `run`, `status`, `skip` and `stop`
  - `run` is required to stream: `streamit run <folders>`, with every option as before
  - `status`, `skip` and `stop` talk to the running stream over a local Unix socket, in a folder only its user can open; no network port is involved
  - `status` shows the state, what is on air and next, uptime, bitrate, frame rate, dropped frames and a download that can't keep up
  - `stop` returns once the stream has ended, and `run` then exits with 0
  - Several streams can run at once, told apart by `--name`; a second one with the same name is refused
- [x] `prepare`: convert every video and exit, without streaming
  - Same options as `run` for folders, config file and quality; `--prepare` gives the output folder
  - Videos already converted are skipped, so a run picks up where the last one stopped
  - Several folders each get a folder of their own inside the prepare folder
- [x] `service install`: run as a systemd service, started at boot and again after a crash
  - Writes a systemd unit with `Restart=always`; prints it when it can't write to /etc without sudo
  - Linux only
- [x] `init`: ask for the basics and write the config file
  - Asks for folders, destination, bitrate, resolution, frame rate and prepare folder
  - Writes a `streamit.json` that `run --config` reads as it is
- [x] Read a JSON input file as an alternative to command-line arguments (`--config streamit.json`)
  - `folder`, `folders`, `exclude`, `destination` (`local`, `youtube` or `twitch`), `port`, `bitrate`, `resolution`, `fps`, `prepareFolder` and `logFolder`, all optional; comments and trailing commas are allowed
  - An option given on the command line wins over the file; relative folders in the file are relative to the file
  - Stream keys are not allowed in it, so it is safe to share: they still come from an option or an environment variable
  - A misspelled or unknown field is an error, not silently ignored
  - Read with `System.Text.Json` source generation, so it works with AOT; the engine holds it, so the desktop app can use it too
  - A JSON Schema for editor suggestions is possible later
- [x] Several video folders, exclusions, and watched folders; logs to standard output
  - Folders are given as arguments, or as `folder` and `folders` in the config file, and play one after another
  - `--exclude` leaves a video out, once per video; each exclusion belongs to the folder that holds it
  - Every folder is watched: a new video that sorts after the one on air plays in the same pass, after waiting 2 seconds for the folder to go quiet so a video still being copied isn't picked up
  - With `--prepare`, new videos are converted as they land; several folders each get a folder of their own inside the prepare folder
- [x] Planned restart before Twitch's 48-hour limit
  - The engine's `PlannedRestartAfter` restarts the sender on purpose when a session has run too long, resuming where it left off
  - The CLI sets it to 47 hours when streaming to Twitch, an hour before the limit

**Done when:** it runs for more than 48 hours on a VPS.

## Milestone 4: Desktop app

- [x] Setup view: platform, stream key, drag and drop, playlist with conversion progress, quality, shuffle, Go live
  - Local, YouTube or Twitch; the key goes in the system keychain, the videos in through a folder picker or drag and drop
  - Quality presets, from "match the videos" to 1080p60 at 6 Mbit/s; shuffle plays them in a random order
  - "Convert ahead of time" turns the whole playlist into the stream's format first, with each video's progress shown, into the user's data folder
- [x] Live view: preview image, now playing and next, connection health, Skip, Stop
  - The preview is a frame of the video on air, grabbed every couple of seconds
  - The numbers come from the engine's statistics: bitrate, frame rate, dropped frames, resolution, CPU, RAM
- [x] Saved sources: folders added once and kept between runs, each ticked on or off
  - Removing a video excludes it from its source, also in later runs; the excluded videos can be searched and included again
  - The playlist can be searched, and new videos in a source join it by themselves, while live too
  - The engine holds the exclusions (`LivestreamSource`), plays several sources in a row (`MultiSource`) and watches folders (`FolderSource`)
- [x] Two-pane setup page and a control-room live page
  - Setup: the playlist and its sources on the left, destination, quality and options on the right, with Go live always in view
  - Live: Skip, Stop, health and uptime in a header, the preview with the video's progress and what's next, the numbers as tiles
- [x] Playlist editing while live: add videos, remove queued ones and move them around
  - Only in the desktop app; the CLI keeps streaming a folder
- [x] Volume and resolution changes apply at runtime, without restarting the stream
  - Sent to the sender `ffmpeg` over ZeroMQ (`zmq`/`azmq` filters), taking effect on the next frame
  - Frame rate and bitrate changes still need a restart; the app says so when they change
  - Switching between "match the videos" (copy) and a quality preset (re-encode) restarts the sender, since the filter chain changes
- [x] Stream key in the system keychain
  - Windows Credential Manager, the macOS Keychain, or the Linux Secret Service; without one, keys are kept for the session and the app says so
- [x] Reminder to mark Twitch streams as reruns
  - Asked before going live to Twitch, and shown as a note while the stream runs

**Done when:** a first-time user goes live without help.

## Milestone 5: Twitch title and category

- [x] Sign in to Twitch, so Streamit can change the stream's details
  - The `channel:manage:broadcast` permission, which covers the title and category, asked for with a code entered on twitch.tv/activate
  - The sign-in is kept like the stream key: in the system keychain on the desktop, in a file only its user can read on a server (`streamit twitch login`)
- [x] Automatic stream title, changed as each video comes on air
  - From a template, like `{video} | 24/7 reruns`, with the video's title and its source; a template without either is one fixed title
  - Too long a title is shortened to Twitch's 140 characters
- [x] Stream category, following each video
  - A video's own category, else the game YouTube lists for it, else its source's category, else the fallback (Always On unless picked)
  - Picked by searching Twitch's categories
- [x] Both in the desktop app's setup page, and in the CLI's options and config file
- [x] Twitch never holds up the stream: a failed change is tried again after 10, 30 and 60 seconds, and a new sign-in is picked up while live
- [ ] Real run on a Twitch channel, once the app is registered with Twitch and its client ID built in
- [ ] Desktop app writes a config file for the CLI
  - Set up in the desktop app with its usual controls (dropdowns, pickers, Twitch category search), then saved as a `streamit.json` the CLI runs as it is
  - Covers what the config file can say: sources, destination, quality, and the `twitch` section with the title template and categories

**Done when:** the title and category on Twitch follow the video on air.

## Milestone 6: First release

- [ ] Check the license terms of the bundled `ffmpeg` build
- [ ] CI on macOS runners too, for a tested macOS build
  - Left out of CI for now: GitHub's Apple Silicon runners are short on capacity, and jobs often never got a machine
  - Intel Macs aren't a way around it: they have even fewer machines, and GitHub retires them in 2027
- [ ] Desktop installers (Windows tested first), server binary
- [ ] Short guide for each version, covering:
  - Upload use (about 2 TB a month at 6 Mbps, whatever is on screen, because of constant bitrate) and disk use (about 2.7 GB per hour of video)
  - Running `prepare` on a stronger PC for a small VPS
  - Platform rules: Twitch Affiliates and Partners are expected to stream mostly live, and repetitive loops can put YouTube monetization at risk

## Milestone 7: More sources

- [x] YouTube source: a whole channel, a playlist or a single video
  - Built on [yt-dlp](https://github.com/yt-dlp/yt-dlp), which lists a channel's or playlist's videos, downloads them and finds their stream links; yt-dlp uses Node or Bun, when one is on the PATH, to read YouTube's player
  - Two modes, picked per source:
    - Download: each video is downloaded once, then plays from disk. Videos join the stream as they finish downloading, and a download is only moved into place once it is complete
    - Stream: each video plays straight from YouTube and nothing is stored. Its links are fetched just before it plays, and they are read in 10 MB requests, because YouTube slows one long request to about real time
  - Streaming is suggested above 50 videos or 10 hours, or when the download (about 1.5 GB per hour) would fill most of the free disk
  - A channel plays oldest first and a playlist in its own order; live and upcoming streams are left out. New videos are found every 30 minutes
  - CLI: `--youtube`, `--youtube-mode download|stream` and `--yt-dlp`. Desktop: an Add YouTube window that shows the video count, total length and download size, and a Test YouTube speed button that reads the first minute of up to 3 streamed videos
- [ ] OneDrive source
- [ ] What happens when a source runs out, as a setting:
  - Loop: start the source again from the top, as now
  - End: stop the stream once the last video has played

## Later: YouTube title and category

- [ ] Sign in to YouTube through Google, for the YouTube Data API; kept like the Twitch sign-in
- [ ] The title follows the video on air, from the same template, shortened to YouTube's 100 characters
  - YouTube allows only so many changes a day: each one uses about 50 of the 10,000 daily API units, so about 200 changes. With short videos, the title changes at most every few minutes there, and the next change waits
- [ ] One of YouTube's video categories, like Gaming or Entertainment, for the whole stream

## Later

- Twitch rerun label
- Schedules and overlays
- Web page for the server
- Controlling a server from the desktop app

## Not in the first release

Everything under Later, plus chat bots, live takeover, multistreaming and hosting Streamit for others.
