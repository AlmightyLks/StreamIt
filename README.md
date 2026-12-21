# streamit

[![CI](https://github.com/AlmightyLks/streamit/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/AlmightyLks/streamit/actions/workflows/ci.yml)
[![Coverage](https://img.shields.io/endpoint?url=https://raw.githubusercontent.com/AlmightyLks/streamit/badges/coverage.json)](https://github.com/AlmightyLks/streamit/actions/workflows/ci.yml)

Streamit loops folders of videos and YouTube channels or playlists as a 24/7 stream on Twitch or YouTube, from a desktop app or the `streamit` command.

## Twitch title and category

Streaming to Twitch, Streamit can change the stream's title and category as each video comes on air.

Sign in once. In the desktop app, it's in the setup page under Twitch channel. On a server:

```bash
streamit twitch login
```

It shows a code to enter at twitch.tv/activate, and asks only to change the title and category. `streamit twitch logout` forgets the sign-in.

The title comes from a template with `{video}` and `{source}` in it, cut to Twitch's 140 characters. The category is the video's own, else the game YouTube lists for it, else its source's, else the fallback, Always On unless set.

On the command line, `--title "{video} | 24/7 reruns"` sets the template, and `--category "Just Chatting"` the fallback. A config file can say more:

```json
{
  "twitch": {
    "title": "{video} | 24/7 reruns",
    "category": "Just Chatting",
    "categories": {
      "clips/speedruns": "Super Mario 64",
      "clips/speedruns/warmup.mp4": "fallback"
    },
    "youTubeGames": true
  }
}
```

`categories` takes sources and single videos, by path or link; `fallback` sends one to the fallback on purpose. `youTubeGames: false` stops asking YouTube for each video's game. `streamit status` shows what was set on Twitch, and why not if it wasn't. Twitch never holds up the stream: if it can't be reached, the change is tried again.
