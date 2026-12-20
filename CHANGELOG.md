# Changelog

## 2.1.0

- New Neon Glass UI: balanced responsive layout, custom themed controls everywhere (dropdowns, menus, sliders, toggles, scrollbars), and a floating mini player when the window is minimized.
- New **Appearance** section between Plugins and Settings: dark/light mode, 12 distinct colour palettes, neon glow intensity, and animation on/off. Choices are saved.
- New **SFX** section: add your own sound-effect files or download SFX packs from Plugins; sounds mix with your voice and music through the audio bridge and your speakers, with volume and stop-all.
- New **Downloads** section below Bookmarks: install the Downloads plugin from Plugins · Tools to download music and play it offline, including through the bridge.
- Plugins window master update: Ad blockers, Extensions, Music, SFX, and Tools categories, live GitHub catalog status, and automatic background updates for installed packs, tools, and the native engine.
- About: the developer photo stays in sync with aburayhan.pro.bd (bundled photo offline), X-TREME CORPORATION links to xtcorp.pro.bd, and Connect with me adds the X-TREME CORPORATION website.
- Third-party credits and licenses are listed in NOTICE.md and kept up to date.

## 2.0.1

- Ensure the header account button always displays **Account**.
- Add **Check for updates** in About. It shows checking, up-to-date, available-version, and download progress states directly in the app.
- Keep automatic checks on launch. Updates download in the background, then show **Install and restart** and **Install later**; a deferred download installs automatically at the next launch.
- Fix Full Setup reporting VB-CABLE as not ready after a successful driver installation.

## 2.0.0

- Keep the lightweight WebView2 browser and retain existing bookmarks, sessions, audio routing, mute shortcuts, settings, and updater behavior.
- Add a searchable, categorized Plugins window backed only by the X-TREME GitHub catalog; extensions and the optional Brave network-filter engine download only when selected.
- Verify GitHub plugin packages with SHA-256 before safe extraction, review extension permissions, and provide enable, disable, pin, update, and remove controls.
- Move AdBlock, AdGuard, and the Brave filter engine out of the app installer into separate optional release packages.
- Migrate previously auto-installed AdBlock and AdGuard from older releases so they appear as optional catalog plugins instead of defaults.
- Apply the supplied purple/cyan design palette, dark surfaces, rounded cards, and Segoe UI Variable typography across the app.
- Remove startup retries for WebView2-managed Clipboard and PDF extensions; only catalog plugins appear in the new Plugins window.
- Add a maintainer workflow for packaging and publishing compatible unpacked extensions to GitHub Releases and listing them in `plugins/catalog.json`.
- Remove Spotify/Google developer API setup. Home now uses the user's local saved links, with one-time migration of valid preview cache links and cleanup of obsolete OAuth tokens.

## 1.5.1

- Fix the AdGuard package SHA-256 so it installs automatically after update.
- Remove the unwanted Microsoft Clipboard Extension and Microsoft Edge PDF Viewer from the app's WebView2 profile on startup.
- Put enable/disable, pin-to-top, and remove controls directly on each extension row, and persist pinned extensions.
- Clarify that extension pinning keeps an item at the top of the manager; WebView2 does not provide browser toolbar popup controls.

## 1.5.0

- Include AdBlock and AdGuard and install them automatically in the app's WebView2 profile. Keep the built-in Brave ad-block filter available separately.
- Add the included extension versions to the Extensions manager with enable, disable, remove, and restore controls; removed extensions stay removed until restored.
- Verify included extension archives before extracting them to the user's app data, and keep user-added extensions separate from the shipped packages.
- Document the GPL-3.0 notices, source projects, WebView2 UI limitations, and the added local storage requirement.
- Add a browser extension manager for compatible local unpacked extensions, with permission review, enable/disable, and removal controls.

## 1.4.0

- Add optional ad and tracker blocking in Settings, powered by Brave's open-source adblock-rust network filter engine.
- Download EasyList and EasyPrivacy only when enabled, cache rules locally, and refresh filter lists automatically.
- Include the native engine and its third-party license notices in Windows and portable builds.
- Explain that streaming, first-party, and page-integrated ads may remain and that some sites may need filtering disabled.

## 1.3.4

- Check for updates whenever the app opens, with no 24-hour delay.
- Automatically restart and apply downloaded updates immediately.

## 1.3.3

- Add an About-page developer card for Abu Rayhan, with his circular profile photo and direct Facebook, personal website, and GitHub links.

## 1.3.2

- Fix Full Setup's post-install check and launch action to use the actual Windows launcher name created by Velopack.
- Show the installer exit code or missing launcher path if a future installation fails, instead of a generic error.

## 1.3.1

- Fix app startup so the main window opens reliably after install and when launched from its shortcuts.
- Enforce one running app window per Windows user session; opening the app again activates the existing window.
- Make the integrated setup a single guided window, with launch-after-install and an app-only install option when VB-CABLE is skipped or needs a restart.
- Keep the integrated per-user Windows install and Apps settings uninstaller, with clearer driver setup status.

## 1.3.0

- Add automatic stable update checks and background downloads from GitHub Releases; updates apply on the next app launch.
- Move managed installs to the current Windows account so future app updates do not require administrator permission.
- Add an integrated first-run setup that bundles VB-CABLE and migrates the previous Program Files installation while preserving app data.
- Add Windows build and release automation, dependency update management, contribution guidance, and the MIT source license.

## 1.2.2

- Keep the current YouTube, YouTube Music, or Spotify page alive when returning from Settings, About, Audio Sharing, Bookmarks, or Home.
- Add a versioned JSON export and restore flow for the complete bookmark collection.
- Add quick microphone and music mute toggles for the virtual call output, plus configurable global keyboard shortcuts.

## 1.2.1

- Fixed setup's VB-CABLE installed check to look for the actual `VBAudioVACMME` service declared by the bundled driver INF.
- Detect the registered driver service through Windows' service registry entry, so a valid installed driver is not rejected by a mismatched service name.

## 1.2.0

- Added a single native Windows setup EXE that installs the app and bundled base VB-CABLE driver.
- Added Program Files installation, Start Menu and desktop shortcuts, and an Add/Remove Programs uninstall entry.
- Added the VB-Audio donationware origin and license notice to the setup and installed files.
- Kept the driver's own installation and possible restart requirements visible to users.

## 1.1.1

- Prefer the Realtek microphone on first launch when no saved microphone is available.
- Save the user's explicit microphone selection and default it for subsequent launches.

## 1.1.0

- Added explicit microphone + app-browser audio mixing to a virtual playback endpoint.
- Added separate voice, music, and master output gain sliders with live level meters.
- Saved selected microphone, virtual output, and mixer levels locally.
- Added start/stop capture controls and virtual cable setup guidance.

## 1.0.1

- Added an explicit OK button to save an active Capture microphone choice and restore it on the next visit.
- Replaced the placeholder play mark with the supplied X-TREME PLAY'S logo in the app branding and Windows icon.
- Clarified that saving a microphone selection does not start capture or audio routing.

## 1.0.0

- Added the native X-TREME PLAY'S WPF shell and branded light/dark themes.
- Added WebView2 navigation, persistent browser sessions, and bookmark management.
- Added local JSON preferences, privacy controls, compact window mode, and audio endpoint inspection.
- Added a self-contained x64 publish workflow with an optional portable data folder.
- Documented WebView2 and Discord audio-routing dependencies and limitations.
