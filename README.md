# X-TREME PLAY'S 3.0.0 — Aurora Stage

**Your Music. Your Space. Your Play.**

A Windows music companion by **Abu Rayhan** (Founder, X-TREME CORPORATION,
Rajapur, Jhalokathi, Bangladesh). Version 3.0.0 is a brand-new app: a new
Aurora Stage frontend and a rewritten backend, with every 2.x feature
carried over and the known problems fixed.

## What it does

- **Eight music services on one stage** — YouTube, YouTube Music, Spotify,
  SoundCloud, Bandcamp, Audius, Jamendo and Internet Archive, each in a
  keep-alive embedded browser (switching never reloads a playing service),
  plus any custom URL.
- **Hybrid API search** — Audius and Internet Archive search through their
  official free APIs inside the app; Jamendo joins with a free `client_id`
  (Settings). Playback always opens the official page. No scraping, ever.
  Downloads appear only where the license explicitly allows them.
- **Now Playing + floating mini player** — the song name is always clear
  (Downloads metadata → API metadata → media session → cleaned browser
  title), with a visualizer driven by the real audio level.
- **SFX board** — instant pads, categories, favourites, keys 1–9, your own
  mp3/wav, SFX-pack plugins, routed into calls.
- **Bookmarks** — up to 100, reorder, provider detection, JSON
  export/restore.
- **Downloads** — offline library and player; link downloads through the
  Music Downloader plugin.
- **Audio Studio** — browser music + microphones mixed to a virtual cable
  (VB-CABLE) with monitor, 0–200% gains, soft limiter, peak meter, quick
  mute and global hotkeys. Capture starts only on Start; nothing is
  recorded or uploaded.
- **Plugins & AdBlock** — curated catalog, direct downloads verified by
  SHA-256 pinned in the catalog, permission review for extensions, native
  Brave adblock engine with EasyList + EasyPrivacy.
- **Appearance** — 12 premium iPhone-style glossy palettes,
  dark/light/system, glass/glow/radius/visualizer sensitivity, reduce
  motion — all live, no restart. Sidebar Quick Mute (Music/Voice)
  without opening Audio Studio.
- **Updates without rate limits** — Velopack `SimpleWebSource` on the
  direct releases download path; plugin catalog over raw.githubusercontent;
  plugin packages are direct release assets. The GitHub API is not used
  anywhere in the app.

## Install

Download **XtremePlays-3.0.0-Full-Setup.exe** from the latest release. It
installs the app per-user and can install the VB-CABLE driver (donationware
by VB-Audio — please support the author). The setup is unsigned, so Windows
SmartScreen may warn. Portable mode: place `portable.flag` next to the exe
(or pass `--portable`); portable builds never self-update.

Requirements: Windows 10 build 19041+ (64-bit), WebView2 Runtime (setup
installs it if missing).

## Build

```powershell
dotnet build src/XtremePlays.App/XtremePlays.App.csproj -c Release -r win-x64
```

Full Setup packaging: `packaging/publish-velopack.ps1`, then `vpk pack`,
then `packaging/build-installer.ps1`. CI builds both App and Setup and
validates `plugins/catalog.json` on every push.

## Privacy

No account, no telemetry, no backend. Sign-ins live only in the app's local
browser profile. See `PRIVACY.md`. Third-party credits: `NOTICE.md`.

## License

MIT — see `LICENSE`. Plugins keep their own licenses (see `NOTICE.md`).
