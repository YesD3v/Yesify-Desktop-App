<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="Assets/banner.png">
    <source media="(prefers-color-scheme: light)" srcset="Assets/banner-light.png">
    <img src="Assets/banner.png" width="560" alt="Yesify">
  </picture>
</p>

<p align="center"><b>A bold, native music player for Windows.</b><br>All of YouTube Music and your Spotify playlists. No account, no ads, unlimited skips.</p>

<p align="center"><a href="https://github.com/YesD3v/Yesify-Desktop-App/releases/latest/download/Yesify.exe"><b>Download Yesify.exe</b></a> &nbsp;·&nbsp; <a href="https://yesd3v.github.io/yesify-desktop/">Website</a></p>

## About

A small, native Windows music player (C# / WPF, no WebView, no Electron).
Paste a Spotify link and it plays, with the audio coming from YouTube.
No account, no Premium, no ads, no skip limits, no telemetry, no obfuscated code.

## Features

- **A bold glass look**: a vivid backdrop in the colors of the cover playing, rounded glass panels, a
  floating player bar, thick icons and heavy type. Album and playlist stats (year, tracks, length) sit in
  their own badges.
- **Library**: Liked Songs, your own playlists, saved ones, and **every album your saved songs come from**,
  as a grid or a list. Filter chips (All, Playlists, Albums), a search that also finds your songs,
  a **Create playlist** button, and **pins** to keep favorites on top. **Drag** tiles to put them in your own order
  (dropped among the pinned ones, a tile is pinned there), or have them A to Z or newest first. On an album's page, the
  songs you haven't saved are grayed out; an album that can't be found on YouTube Music shows the songs
  you saved from it. The sidebar collapses to an icon strip.
- **Cinema**: the whole window becomes the song, with a big cover, the title and controls, and huge
  lyrics that fade into the background (Esc to leave). Skipping cross-fades the cover and brings the new
  song's lyrics in once they're ready.
- **Two looks, dark or light**: liquid glass, or Halftone (flat, with one accent color), each dark, light or the same
  as Windows. Either one wears a **color theme**: Dynamic follows the cover of what's playing or the page you're on, or
  pick a ready-made one, or make your own. Home opens with My Mix and a visualizer that moves with the music (a ring around the
  playing cover, five bold bars, or a waveform, in Settings, Appearance).
- **Six languages**: English, Deutsch, Español, Français, Italiano and Português (Brasil). Yesify speaks the one Windows
  does, or pick another in Settings, Appearance.
- **Background settings** for liquid glass: tint, brightness, and an optional slow motion with a frame-rate
  cap (5 to 120 FPS).
- **Covers your way**: mixes show the artist's photo in full or as dots, in a color of their own or the background's, or
  one picture of yours, with or without their name; genres are drawn with dots, icons or plain text.
- **Your own music**: drop MP3, M4A, AAC, FLAC, WAV or WMA files (or whole folders) on the window, or put them in
  `%APPDATA%\Yesify\Music`. Titles, artists and covers come from their tags.
- **Import** (in Settings): paste a public playlist, album or song link from Spotify, Apple Music,
  YouTube Music, YouTube, SoundCloud or Deezer. Apple Music playlists come in up to their first 50 songs
  and SoundCloud playlists up to their first 5 (what those sites show visitors). Songs Yesify isn't sure it found are
  shown afterwards, with others to listen to and pick from; **Wrong Song?** in any song's menu does the same.
  Songs it couldn't find at all are kept in a list in Settings, Import, to search for yourself or look again.
- **Sound** (in Settings): speed (0.5× to 2×) and pitch (an octave either way), apart or together like a record; reverb
  in three rooms; slowed, slowed + reverb and nightcore in one click; 8D audio that circles your head; an equalizer with
  presets, five bands you drag and curves of your own to save. Any of it can be **just for one song**.
- **The same loudness for every song**: loud ones are turned down and quiet ones up (BS.1770, like streaming services
  do), with a limiter so nothing clips.
- **Speakers and headphones**: play on any of them, whatever Windows uses. Pulling out your headphones pauses the music.
- **Music quality**: High (Opus, ~150 kbps), Normal (AAC, 128 kbps) or Data saver (Opus, ~50 kbps).
- **Quick starts**: songs play in about half a second, straight from memory while they download. The
  audio cache can be turned **Off**, so nothing is kept on disk.
- **Your own playlists** with a title, description, author and cover picture. Right-click any song to
  add it to one. Imported playlists can be edited too (they become your own copy).
- **Search** (Ctrl+K) swipes down over whatever is open: your library answers instantly, and all of YouTube
  Music as you type: songs, artists, albums and playlists, including playlists made by the community. Your last searches
  wait under the empty box.
- **YouTube Music browsing**, no account: artist pages (a wide photo, top songs, albums, singles & EPs, videos, live
  performances, playlists, "Fans might also like", who they are, and an endless **Mix**), album pages and playlists of any
  length. Save albums and playlists to your library; play, queue or add a whole artist, album or playlist to one of your
  playlists from its right-click menu.
- **Follow artists** with the bell on their page, and hear about it when they release an album, EP or single. What came
  out is also on Home.
- **Start Radio** from any song, **Go to Artist / Go to Album** from any song (also by clicking the names
  in song lists and the player bar), and **Back** and **Forward** (title bar or the mouse's buttons).
- **Find and sort** inside any playlist or album: by title, artist, album, length or newest first. Scrolled
  down, a slim bar keeps its name and the play button at hand.
- **Pinned** playlists and albums (right-click a tile in the Library) are also in the sidebar, as small covers.
- **Loading that feels instant**: every page shows glass placeholders with a shine sweeping across the
  moment you click, and is built behind them, so opening a page never stutters. Long lists only build
  the rows on screen.
- **Queue**: a resizable side panel (shared with Lyrics), one timeline: the songs that played (scroll up from the playing
  one to go back), the playing song on its own card, then Up next. Drag songs to reorder, take one out (and put it
  back), save it as a playlist, or clear it (and take that back). The queue is saved between sessions.
- **Right-click anything**: songs, playlists, albums, mixes and artists (on Home, in the Library, in
  the queue and in the player bar) all have Play next, Add to queue (in order or shuffled) and Add to
  playlist, and Copy Link to send them to someone. Long menus scroll.
- **Shuffle that remembers**: songs you haven't heard lately come first, so a big playlist doesn't
  keep repeating the same songs. Click shuffle a second time for **smart shuffle**: songs like the list's own are mixed
  in (one in three, four or five) and marked in the queue; a third click takes them out again.
- **Synced lyrics**, matched to the exact length of the audio playing: word-by-word timing from NetEase
  Cloud Music's public lyrics when available, otherwise line timing from [LRCLIB](https://lrclib.net) or YouTube Music.
  Apple Music-style: the sung line is bright, the others are blurred and dimmed by distance (clear while you
  scroll), each line travels to its place on its own, and on word-timed lyrics each word fills in white
  as it's sung. Click a line to jump to it. Early or late? Nudge them; wrong? Switch to another place's, and both are
  remembered for that song. Size, spacing and blur are yours to set, for the side panel and for Cinema. The next song's
  lyrics are fetched ahead of time, and downloaded songs keep theirs. Optional **translations** under each line: only when
  that's switched on, the words are sent to Google Translate.
- **Sleep screen**: after a few minutes untouched (30 s to never, in Settings) the panels are unloaded, memory is trimmed
  and a big clock, the song or the moving dots show, full screen when Yesify is the window in front. Any input wakes it.
- **Miniplayer**: a small window that stays on top, in the colors of the album cover. Resize it freely: wide puts the
  cover on the left, tall puts it on top. It can show the line being sung, go see-through, snap to the screen's edges and
  open by itself when Yesify is minimized. It can also **let clicks pass through** to the game or app under it (always,
  or only while something is full screen); hold Ctrl over it to use it.
- **Explore**: new albums to flip through, what's hot right now, this year's releases by artists like yours, your
  country's charts, and every mood and genre. Rows go on sideways, so nothing hides behind a "Show all".
- **Not interested** in a song, an artist, an album or a whole type of music; and **Settings, Recommendations** decides
  how Home, Explore, mixes and what plays next are picked.
- **Updates in the app**: Yesify looks for a newer release when it starts and every few hours, and shows what's new in
  every version since yours. The download goes on while you listen, can be paused, and picks up where it was after a lost
  connection or a restart. It's checked against GitHub's SHA-256 and goes in the next time Yesify starts, or right away
  with **Restart now**; Yesify never restarts on its own. Skip a version, or have new ones downloaded by themselves
  (Settings, About).
- **Closing the window (X) keeps the music playing** from the tray icon. While closed, the UI is
  unloaded and memory is trimmed. `Yesify.exe --tray` starts straight into the tray. The window comes back where it was.
- **Windows media controls**: the song, artist, cover and timeline show in the Windows media flyout and
  lock screen, and anything that reads Windows media sessions can control playback.
- **Discord Rich Presence** (on by default, in Settings): "Listening to Yesify" with the song, artist, album, cover,
  progress and buttons, each of which can be switched off. Settings shows what friends will see.
- **Taskbar buttons**: Previous, Play/Pause, Next and Mute under the window preview when you hover
  Yesify in the taskbar.
- **Notifications** are a small pill at the top: a circle while something is being done, which turns into a
  check mark. When something goes wrong it's red and short; clicking it opens the log.
- **Keyboard shortcuts** for everything, with keys of your choice, and any of them can work in other apps and games too.
  Media keys, Space to play/pause, Ctrl+←/→ to skip, Ctrl+K to search, Ctrl+, for Settings.
- Explicit songs play uncensored: YouTube Music marks explicit uploads, and Yesify picks the version
  that matches Spotify's.
- **Fast starts**: finding a song's audio on YouTube (the slow part, 2.5 to 4 s) starts ahead of time,
  for the next song as soon as one starts and for any song the pointer rests on, so clicks play almost
  at once.
- The next song is pre-downloaded, so skips are near-instant. Played songs are cached up to a size you
  pick in Settings (100 MB to 50 GB); the songs you play most are kept longest.
- **When the internet drops**, nothing is skipped: the song playing goes on from what's already here, then what's
  on your PC plays, and the next song waits and starts by itself once the connection is back.
- **Downloads**: keep a song (right-click, Download) or a whole playlist (the arrow on its page) to play
  without the internet. They live in `%APPDATA%\Yesify\Offline`, apart from the cache and its limit,
  until you remove them. **Offline mode** plays only what's on your PC and asks the internet for nothing.
- **Keep it where you like**: downloads, your files and the cache can move to another folder or drive (Settings, Storage).
- **Stats for nerds** (Ctrl+Shift+S): where the song comes from, its format and loudness, and what's done to it.

Long playlists: the first 100 songs come from Spotify's public embed page, and the rest load in the
background through Spotify's player backend, using the anonymous token the embed page hands every
visitor. That backend is undocumented. If Spotify changes it, you'll get the first 100 songs instead of
an error.

## Build and run

Needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows 10 or 11.

```
dotnet run -c Release
```

Or double-click `Yesify.bat`, which runs the published exe if there is one and otherwise builds from
source.

To build the single portable exe that `Yesify.bat` launches (about 160 MB, no .NET install needed). It
is left uncompressed on purpose: Windows maps it from disk on demand, while a compressed exe would have
to unpack itself into RAM.

```
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o publish
```

`Yesify.exe "some song"` or `Yesify.exe <link>` opens straight to that search or link.
`Yesify.exe --simulate-update` offers the latest release and goes through a whole update (real download and
checksum) without replacing anything, to see the updater in action.

## Your data

Everything stays on your PC, in `%APPDATA%\Yesify`:

| File | Contents |
| --- | --- |
| `settings.json` | Settings (including the background and pinned tiles) and the playlists/albums imported into your library |
| `songs.json` | What's set for one song: its sound, its lyrics' timing and source, and the upload you picked |
| `liked.json` | Liked Songs |
| `playlists.json` | Your own playlists (their pictures are in `covers\`) |
| `listening.json`, `not-interested.json`, `releases.json` | What you played, what's kept out of your recommendations, and the artists you follow |
| `session.json` | The song, position and queue to pick up where you left off |
| `missing-songs.json` | Imported songs that couldn't be found on YouTube |
| `library-tracks.json` | Songs of imported playlists, for library search |
| `Music\` | Your own music files (`local-music.json` remembers their tags) |
| `Offline\` | Songs you downloaded (`offline.json` is their list, `lyrics\` their lyrics) |
| `place.json` | Where `Music`, `Offline` and the cache are, if you moved them |
| `covers.json`, `artist-photos.json`, `spotify-tracks-v2.json`, `matches-v4.json`, `loudness.json` | Caches: cover and photo URLs, track details, which YouTube upload each song plays, and how loud it is |

Writes go to a temp file first and are then swapped in, so a crash can't corrupt them. Audio is cached
in `%LOCALAPPDATA%\Yesify\cache`.

## How it works

| File | Role |
| --- | --- |
| `Services/SpotifyEmbedService.cs` | Reads track lists from Spotify's public embed page (`open.spotify.com/embed/...`) |
| `Services/CoverService.cs` | Per-song covers from Spotify's public oEmbed endpoint |
| `Services/YouTubeService.cs` | Matches each song to a YouTube Music upload (artist, title, duration, explicit version) and downloads the audio with [YoutubeExplode](https://github.com/Tyrrrz/YoutubeExplode) |
| `Services/Mp4Fixer.cs` | Removes an edit-list box that makes Windows decode some YouTube files as silence |
| `Services/AudioPlayer.cs` | NAudio + Windows Media Foundation playback, plus a smooth playback clock for lyrics |
| `Services/PreciseSeekReader.cs` | Sample-exact seeking (Media Foundation's own seeking lands up to 14 s off on these files) |
| `Services/AudioEffects.cs` | Speed and pitch (WSOLA time-stretching, then resampling), reverb, 8D and the limiter |
| `Services/Loudness.cs` | How loud a song is (BS.1770), for playing them all the same |
| `Services/AudioOutputs.cs` | Speakers and headphones: the list, and noticing when one is unplugged |
| `Services/SongPrefs.cs` | What's set for one song only |
| `Services/StoragePlace.cs` | Where the music is kept, and moving it |
| `Services/OfflineMusic.cs` | Songs you downloaded: the Offline folder and its list |
| `Services/LocalMusic.cs` | Your own files: the watched folder and their tags ([TagLibSharp](https://github.com/mono/taglib-sharp)) |
| `Services/Translator.cs` | Lyrics translations, when switched on |
| `Services/LyricsService.cs` | Lyrics from NetEase (word by word), LRCLIB and YouTube Music, and picking the best |
| `Services/Recommender.cs`, `Services/Charts.cs` | Home's mixes and picks; Explore's charts |
| `Services/Releases.cs` | New music from the artists you follow |
| `Services/Shortcuts.cs` | What has a keyboard shortcut, and its keys |
| `Services/LibraryService.cs` | Your playlists and the library search index |
| `Services/LikedService.cs` | Local Liked Songs |
| `Services/Updater.cs` | Looks for a newer release on GitHub (or newer commits, for builds from source), downloads it with pauses and resuming, checks its SHA-256, and puts it in when Yesify closes or starts |
| `Services/DiscordPresence.cs` | Discord Rich Presence over Discord's local pipe (no SDK) |
| `MediaSession.cs` | Windows media session (SystemMediaTransportControls) through plain COM calls |
| `LyricsAnimator.cs` | The Apple Music-style word sweep and the dots during instrumental breaks |
| `Theme.cs` | The two looks, dark and light |
| `L.cs`, `Languages/*.json` | What Yesify says in each language |
| `Motion.cs` | The curve everything moves with, and how buttons and rows give in when pressed |
| `HoverSlide.cs` | The highlight that slides to whatever the pointer is on |
| `Frost.cs` | Frosted-glass pop-ups (blurs a live picture of the window behind them) |
| `Icon.cs` | The app's bold, rounded vector icons (and the taskbar button pictures) |
| `AsyncImage.cs` | Cover loading off the UI thread, a disk cache, and a size-capped memory cache |
| `ViewModels/MainViewModel*.cs` | Playback, queue, shuffle and repeat, library, playlists, settings |

Note: streaming audio from YouTube outside YouTube's own apps goes against YouTube's Terms of Service.
If YouTube changes something and playback breaks, update the YoutubeExplode package first.

## Translations

English is in the code; each other language is one file in `Languages/`, English → theirs. To fix a text, change its
right-hand side (keep `{0}`, `{1}`, in any order). To add a language, copy one of them, translate it, and add it to the
list at the top of `L.cs`. Texts a file doesn't have show in English; `python Languages/check.py` lists them.

## License

Copyright (C) 2026 YesD3v.

Yesify is free software under the **GNU General Public License, version 3 only** ([LICENSE](LICENSE)), with
additional terms that [NOTICE.md](NOTICE.md) spells out. It comes with **no warranty**.

You may use, change and share it. If you share it, or anything built from it, you must:

- share the complete source code under this same license;
- keep the copyright notices and credit YesD3v;
- say what you changed, and give it **another name and icon**: "Yesify" and its logo aren't part of the license.

The libraries Yesify uses are credited in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Yesify isn't affiliated with Spotify, YouTube, Google, Discord or any other company, and hosts no music,
lyrics or artwork. You're responsible for how you use it.
