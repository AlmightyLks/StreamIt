# Streamit roadmap

Streamit loops a pool of videos as a 24/7 stream on Twitch or YouTube, without the streamer dealing with encoder settings. It comes as a desktop app (GUI) and a server command (`streamit`, CLI) that share one engine.

Everything we write is C#, published with Native AOT and full trimming. `ffmpeg` and `ffprobe` do the video work as separate programs.

## Milestone 0: Project setup

- [x] Solution with `Streamit.Engine`, `Streamit.Cli` and `Streamit.Desktop`
- [x] Empty CLI and desktop app publish with AOT without warnings on Linux
- [x] `Streamit.Tests` with MSTest, Shouldly and code coverage (100% of engine lines)
- [x] Fast test suite, so it can run on every change (about 6 seconds for all tests). Streaming tests run at 8x speed and stop as soon as the output has what they check, not after a fixed time; only the speed test runs in real time. Keep it this fast as tests are added.
- [x] CI on Windows and Linux runners (Native AOT builds on the target system)

## Milestone 1: Prove continuous playback

- [x] Feed several files into one long-running `ffmpeg` stream, switching files without a reconnect
- [x] Local test output over UDP, playable in VLC
- [x] RTMP destination, with a YouTube preset over encrypted RTMPS and the stream key masked in logs
- [x] Stream quality tests: every frame arrives unchanged and in order; audio and video stay continuous and together; re-encoded output has one size and a keyframe every 2 seconds; stream time advances at real-time speed across file switches
- [x] Pacing on one clock in the sender, so the stream no longer runs ahead by about half a second at each file switch
- [x] Each file placed by its real timestamps per stream, so audio and video no longer overlap at switches ("Non-monotonic DTS")
- [ ] Twitch preset
- [ ] Test on real Twitch and YouTube test streams

**Done when:** transitions don't disconnect or desync over many loops. If this fails, the fallback is re-encoding live, which costs much more CPU or GPU.

Locally this works: timestamps stay continuous across switches and loops. Without re-encoding, every file must share the same codec, resolution and frame rate, and YouTube also needs a keyframe at least every 4 seconds; files that break this make YouTube report poor stream health.

## Milestone 2: Engine

- [x] Read each file's length with `ffprobe` and skip files that can't be read
- [x] Keep playing when one file fails
- [x] Optional video bitrate, re-encoded live
- [ ] Fixed output resolution, so re-encoded videos don't all take the first file's size
- [ ] Check each file's format with `ffprobe`, and warn about files YouTube won't take as they are (keyframes over 4 seconds apart, a different resolution)
- [ ] Convert to H.264 and AAC, 1080p30, 6 Mbps, keyframe every 2 seconds (720p preset for slower uploads, hardware encoding if available)
- [ ] Cache converted files
- [x] Folder source: every video file (`.mp4`, `.mkv`, `.mov`, `.webm` and other common formats), in name order, looping forever
- [ ] Playlist that can change while live, with shuffle
- [ ] Watchdog that restarts a stopped or stalled stream, waiting longer after each failure

**Done when:** the stream survives a dropped network connection.

## Milestone 3: Server CLI

- [x] Early CLI for testing: video folder, `--port`, `--bitrate`, Ctrl+C to stop
- [ ] `init`, `prepare`, `run`, `status`, `skip`, `stop`, `service install`
- [ ] `status`, `skip` and `stop` talk to the running stream over a local Unix socket
- [ ] One config file, watched video folder, logs to standard output
- [ ] Stream key from an environment variable or an owner-only file
- [ ] Planned restart before Twitch's 48-hour limit
- [ ] Docker image

**Done when:** it runs for more than 48 hours on a VPS.

## Milestone 4: Desktop app

- [ ] Setup view: platform, stream key, drag and drop, playlist with conversion progress, quality, shuffle, Go live
- [ ] Live view: preview image, now playing and next, connection health, Skip, Stop
- [ ] Go live as soon as one video is ready
- [ ] Stream key in the system keychain
- [ ] Sleep prevention and resume after reboot
- [ ] Reminder to mark Twitch streams as reruns

**Done when:** a first-time user goes live without help.

## Milestone 5: First release

- [ ] Check the license terms of the bundled `ffmpeg` build
- [ ] CI on macOS runners too, for a tested macOS build (left out of CI for now: GitHub's Apple Silicon runners are short on capacity, and jobs often never get a machine)
- [ ] Desktop installers (Windows tested first), server binary, Docker image
- [ ] Short guide for each version, covering:
  - Upload use (about 2 TB a month at 6 Mbps) and disk use (about 2.7 GB per hour of video)
  - Running `prepare` on a stronger PC for a small VPS
  - Platform rules: Twitch Affiliates and Partners are expected to stream mostly live, and repetitive loops can put YouTube monetization at risk

## Later

- Twitch and YouTube login (title, rerun label)
- Schedules and overlays
- Web page for the server
- Controlling a server from the desktop app

## Not in the first release

Everything under Later, plus chat bots, live takeover, multistreaming and hosting Streamit for others.
