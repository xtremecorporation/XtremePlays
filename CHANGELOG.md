# Changelog

## 3.0.0

Aurora Stage — a brand-new app. New frontend, new backend, same features
and goal; the 2.x code was moved to backup, not carried over.

- Aurora Stage UI: floating glass sidebar in five groups, minimal
  professional layout, motion throughout. Premium iPhone-style glossy
  palettes: deep neutral base, rich accent used sparingly, never flooding
  the whole app with one saturated colour.
- Eight services: YouTube, YouTube Music, Spotify, SoundCloud, Bandcamp,
  Audius, Jamendo, Internet Archive — keep-alive WebViews, 3 pinned +
  All Services hub, custom URLs.
- Hybrid API search in our own UI: Audius + Internet Archive keyless,
  Jamendo with a free client_id, SoundCloud WebView until API approval.
  No scraping. License-gated downloads only.
- Song name everywhere: Downloads metadata → API metadata → media session
  → cleaned browser title → service name, with an honest source caption.
- Real-level visualizer (WASAPI peak / mix level) in the player bar, mini
  pill, artwork tile, rows and hero. Silence rests flat; pause settles.
- Floating mini player pill: marquee title, drag, remembered position,
  tray menu, single instance.
- 12 palettes × dark/light/system, glass/glow/radius/sensitivity sliders,
  dynamic accent, reduce motion, live preview — instant and persisted.
- Plugins: raw catalog fetch with the real parse error shown (no more
  silent "offline" fallback), category tabs that wrap instead of
  overflowing, SHA-256 pinned in the catalog, direct release downloads,
  permission review, background auto-update for non-extension plugins.
  New packs: SponsorBlock, Return YouTube Dislike, DeArrow and Music
  Downloader (assets on the v3.0.0 release, SHA-256 pinned). SFX packs
  and All-Services entries are dynamic from GitHub
  (`plugins/catalog.json`, `plugins/services.json`) — new packs/services
  appear without a new app version.
- Unlimited update path: Velopack SimpleWebSource on
  releases/latest/download; no GitHub API anywhere in the app.
- Backend fixes: adblock filter lists refresh periodically in long
  sessions and never block top-level pages; audio device hotplug is
  detected and reported; soft limiter instead of hard clipping; settings
  and plugin state keep .bak backups and restore from them; crash log +
  step log; recursion guards on refresh loops; Setup driver install has a
  timeout and reports driver-ready correctly; CI builds Setup too and
  validates the plugin catalog.

## 2.1.0

Previous release line (see GitHub releases for details).
