# Changelog

## 3.0.7

- Reinstalling after uninstall now works smoothly: setup recognizes
  leftover app files from a previous install and replaces them, and
  uninstall removes the app files completely even if the app was
  still running. Your settings, login, bookmarks and downloads are
  kept by default — removal stays an explicit tick choice.
- Hearing output now moves browser music too, together with SFX and
  Downloads, to the one device you select — and selecting applies
  immediately, with no extra step.

## 3.0.6

- Fixed the uninstaller: a fresh Full Setup install now registers the
  classic uninstaller correctly, so uninstalling from Windows Settings /
  Control Panel shows the options dialog, removes the app, shortcuts and
  registry entries completely, and opens the thank-you page. Your
  settings, login, bookmarks and downloads are kept by default — removal
  stays an explicit tick choice.
- The account button beside Bookmarks now opens Google sign-in directly
  inside the app, so YouTube, YouTube Music and Spotify sign-in is easier.
  Dialogs and toasts are no longer hidden behind web pages.
- Hearing output is now one clear choice with a Save & Apply button:
  select a speaker or headphone, save, and music, sound effects and
  downloads move there immediately — no need to start sharing first.
  System default follows Windows output changes automatically.
- Sound effects in calls are clearer and reliable: SFX keep their own
  level (music mute no longer silences them in Discord), long effects
  play in full, and sharing reconnects by itself when microphones or
  outputs are switched or unplugged.
- Soundboard categories now come from your actual packs, and settings
  backups can no longer be overwritten by a corrupt file.

## 3.0.5

- New classic professional Windows installer: welcome, license
  agreement, component and shortcut tick options (desktop / Start
  Menu), install location, progress and finish screens — the familiar
  setup flow, with X-TREME PLAY'S branding. The VB-CABLE audio driver
  is an optional component inside the same setup (donationware notice
  in the agreement; Windows asks permission for the driver step, and
  declining it still installs the app). Silent install is supported
  with `/VERYSILENT` for Store/winget-style deployment.
- Proper uninstaller with tick options: remove settings/bookmarks/
  plugins/soundboard, remove downloaded music, and remove the shared
  VB-CABLE driver are all separate choices, unticked by default, so
  nothing of yours is deleted unless you choose it. After uninstall a
  thank-you page opens in your browser.
- Auto-updates are unchanged: the classic installer lays down the same
  Velopack installation, so existing installs update to 3.0.5
  automatically and keep their settings and downloads. Fresh installs
  get the new installer and uninstaller.

## 3.0.4

- New "Hearing" section in Audio Studio with two independent output
  selectors: Sound Effects output and Browser Music output. Each can be
  System default (Windows) or any speaker/headphone — same device or
  different devices, your choice, remembered. SFX output applies
  immediately; browser music is routed in-page (setSinkId) and applies to
  open services, or when a service next opens.
- SFX and music now come out of the same device by default: System
  default follows the same Windows output browser music uses, instead of
  a different default that could send music to the sound box and SFX to
  the headphone with no way to switch. The SFX board shows the current
  output device; tapping it opens Audio Studio.
- SFX toggle: clicking the SFX that is already playing stops it.
  Clicking a different one still stops the previous and plays the new.
- The floating mini player shows the playing SFX (name + visualizer);
  its pause button stops the SFX, then the music display returns.
- AI noise reduction: the old noise reduction is replaced by RNNoise
  AI noise reduction — Krisp-like voice cleanup that runs locally in
  the app, free and open-source, with one AI toggle. Fan/room noise
  is removed from your voice before it reaches the call; no cloud, no
  subscription.
- Bottom player bar: Music and SFX volume sliders are now the same size,
  aligned, both always visible.
- Music lag fixes: the active service no longer drops to low-memory
  mode when you open another section, hidden services are not
  background-throttled by Chromium, and visualizer/UI updates are
  throttled so they do not steal cycles from playback.
- The app window can now be made much smaller (down to 900x600): the
  sidebar collapses to an icon rail and the player bar adapts instead of
  clipping.
- SFX Pop Out: the SFX board now has a "Pop out" button that opens a
  small floating overlay (search, category chips, pads, favourites,
  SFX volume, stop all). It stays on top while you play or talk — the
  main window can be minimized and the overlay stays. Drag it by its
  header, resize it from any edge, pin/unpin always-on-top; size,
  position and pin are remembered. Playing state and volume stay in
  sync with the main board both ways.
- Hide from screen recording / screen share (Settings → Recording):
  the SFX pop-out and mini player stay visible to you but are hidden
  from OBS, screen share and most recorders. The main window stays
  visible. Needs Windows 10 version 2004 or newer; some capture
  methods may still see them.
- Performance: plugin catalog, avatar sync and update checks now run
  after the first screen is up instead of competing with startup; the
  SFX board reuses its built pads when nothing changed (favourite and
  play-state updates no longer rebuild the whole board); artwork and
  logos decode near their display size; visualizer/browser polling
  pause for windows nobody can see.

## 3.0.3

- Audio sharing feedback fix: your voice no longer repeats or echoes back
  to you. The microphone list no longer offers virtual-cable capture
  devices (CABLE Output), the call output must be the virtual cable
  (CABLE Input) instead of speakers, monitors never point at a cable, and
  browser-music capture never includes the app's own output.
- SFX during sharing plays clean: the soundboard is now pulled on a steady
  clock instead of browser-audio packets, with drift control so clips do
  not glitch or stutter while sharing is live.

## 3.0.2

- One SFX at a time: playing a sound now stops the previous SFX
  immediately, so two dialogue clips never talk over each other. Clicking
  the same sound again restarts it from the beginning. Music and Downloads
  playback are unaffected.

## 3.0.1

- SFX board fixes: clicking anywhere on a sound card plays it (favourite
  and Remove buttons still act on their own), and the play button shows a
  playing state while that sound is audible, reverting when it finishes.
- You always hear your own SFX: with audio sharing live and Monitor on but
  no monitor device chosen, the app now monitors on your real default
  output (never the virtual cable), and local SFX/Downloads playback picks
  a real speaker/headphone instead of blindly following a Windows default
  that points at VB-CABLE.
- Bangla Dialogue SFX packs 1–6 (113 dialogue clips, Bangla names) are live
  in Plugins → SFX through the dynamic catalog — no app update was needed
  for the packs themselves.
- SFX play diagnostics are written to the step log (sound, sharing and
  monitor state) so silent-playback reports can be traced.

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
