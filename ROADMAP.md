# Streamit roadmap

Streamit loops a pool of videos as a 24/7 stream on Twitch or YouTube, without the streamer dealing with encoder settings. It comes as a desktop app (GUI) and a server command (`streamit`, CLI) that share one engine.

Everything we write is C#, published with Native AOT and full trimming. `ffmpeg` and `ffprobe` do the video work as separate programs.

## Milestone 0: Project setup

- [x] Solution with `Streamit.Engine`, `Streamit.Cli` and `Streamit.Desktop`
- [x] Empty CLI and desktop app publish with AOT without warnings on Linux
- [ ] CI on Windows, Linux and macOS runners (Native AOT builds on the target system)

## Milestone 1: Prove continuous playback

- [ ] Feed several files into one long-running `ffmpeg` stream, switching files without a reconnect
- [ ] Test on real Twitch and YouTube test streams

**Done when:** transitions don't disconnect or desync over many loops. If this fails, the fallback is re-encoding live, which costs much more CPU or GPU.

## Milestone 2: Engine

- [ ] Check each file with `ffprobe`
- [ ] Convert to H.264 and AAC, 1080p30, 6 Mbps, keyframe every 2 seconds (720p preset for slower uploads, hardware encoding if available)
- [ ] Cache converted files
- [ ] Playlist that can change while live, with shuffle
- [ ] Watchdog that restarts a stopped or stalled stream, waiting longer after each failure

**Done when:** the stream survives a dropped network connection.

## Milestone 3: Server CLI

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
