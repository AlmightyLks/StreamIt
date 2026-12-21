# streamit

[![CI](https://github.com/AlmightyLks/streamit/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/AlmightyLks/streamit/actions/workflows/ci.yml)
[![Coverage](https://img.shields.io/endpoint?url=https://raw.githubusercontent.com/AlmightyLks/streamit/badges/coverage.json)](https://github.com/AlmightyLks/streamit/actions/workflows/ci.yml)

Streamit loops a pool of videos as a 24/7 stream on Twitch or YouTube, without the streamer dealing with encoder settings. It comes as a desktop app (GUI) and a server command (`streamit`, CLI) that share one engine.

## Table of contents

- [Users](#users)
  - [Desktop app](#desktop-app)
  - [Command line](#command-line)
  - [Configuration file](#configuration-file)
- [Developers](#developers)
  - [Prerequisites](#prerequisites)
  - [Building](#building)
  - [Project structure](#project-structure)
  - [Testing](#testing)
- [Roadmap](#roadmap)

## Users

### Desktop app

The desktop app is the easiest way to go live. Pick a destination (local test, YouTube or Twitch), add video folders or YouTube links, choose a quality preset, and press Go live.

- **Sources**: add folders once and they're kept between runs; new videos join the playlist automatically, even while live
- **Playlist**: drag to reorder, shuffle, remove queued videos — all while the stream runs
- **Quality presets**: from "match the videos" (no re-encoding) to 1080p60 at 6 Mbit/s; volume and resolution changes apply instantly, frame rate and bitrate on the next start
- **Twitch integration**: sign in once and the stream title and category follow each video on air
- **Live view**: preview, bitrate, frame rate, dropped frames, CPU and RAM — collapsible to stay out of the way
- Stream keys and Twitch sign-in are stored in the system keychain (Windows Credential Manager, macOS Keychain, Linux Secret Service)

### Command line

The `streamit` command runs on a server or VPS:

```bash
# Stream a folder to a local UDP port (playable in VLC)
streamit run /path/to/videos

# Stream to Twitch
streamit run /path/to/videos --twitch-key YOUR_KEY

# Stream to YouTube
streamit run /path/to/videos --youtube-key YOUR_KEY

# Stream a YouTube channel or playlist
streamit run --youtube "https://youtube.com/@channel" --youtube-mode stream

# Re-encode to a specific quality
streamit run /path/to/videos --bitrate 6000 --resolution 1920x1080 --fps 30

# Sign in to Twitch for automatic titles and categories
streamit twitch login
```

Stream keys can also come from environment variables: `STREAMIT_TWITCH_KEY` and `STREAMIT_YOUTUBE_KEY`. An option on the command line wins over the environment.

### Configuration file

Instead of command-line options, put everything in a JSON file:

```bash
streamit run --config streamit.json
```

```json
{
  "folders": ["/videos/a", "/videos/b"],
  "exclude": ["/videos/a/skip.mp4"],
  "destination": "twitch",
  "bitrate": 6000,
  "resolution": "1920x1080",
  "fps": 30,
  "prepareFolder": "/prepared",
  "logFolder": "/logs"
}
```

Relative paths are relative to the file. Comments and trailing commas are allowed. Stream keys are not allowed in the file — they still come from options or environment variables, so the file is safe to share. An option given on the command line wins over the file.

## Developers

### Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download)
- `ffmpeg` and `ffprobe` on the PATH (with `libzmq` for runtime volume/resolution changes)
- For YouTube sources: `yt-dlp` on the PATH

### Building

```bash
# Build everything
dotnet build Streamit.slnx

# Publish the CLI as a native binary (Native AOT)
dotnet publish src/Streamit.Cli -c Release -r linux-x64

# Publish the desktop app (Native AOT)
dotnet publish src/Streamit.Desktop -c Release -r linux-x64
```

Replace `linux-x64` with `win-x64` or your platform's RID. Everything is C# published with Native AOT and full trimming; `ffmpeg` and `ffprobe` do the video work as separate programs.

### Project structure

| Project | What it is |
|---|---|
| `src/Streamit.Engine` | The shared engine: streaming, sources, destinations, encoding, Twitch/YouTube APIs |
| `src/Streamit.Cli` | The server command (`streamit`), built on `System.CommandLine` |
| `src/Streamit.Desktop` | The desktop app (Avalonia), built on the engine |
| `tests/Streamit.Tests` | MSTest suite with Shouldly; 100% line coverage of the engine is required |

The engine has no dependency on Serilog or any UI framework; it reports through hooks the CLI and desktop app set up.

### Testing

```bash
# Run all tests
dotnet test Streamit.slnx

# Run with coverage (same as CI)
dotnet test Streamit.slnx --coverage --coverage-settings tests/coverage.config \
  --coverage-output-format cobertura --coverage-output coverage.cobertura.xml
```

The suite runs in about 10 seconds. Streaming tests run at 8x speed through an internal read rate; only the speed test runs in real time. CI requires 100% line coverage of the engine on Linux — the build fails and lists any uncovered lines.

## Roadmap

See [ROADMAP.md](ROADMAP.md) for what's done, what's next, and what's planned.
