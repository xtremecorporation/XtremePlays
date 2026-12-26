# Third-party notices — X-TREME PLAY'S 3.0.6

X-TREME PLAY'S itself is licensed under the PolyForm Noncommercial License 1.0.0 (see `LICENSE`). The components below
keep their own licenses; this file is the credit record, and the same
notices ship in the app's About screen and the installer's ThirdParty folder.

## Bundled / linked

- **Microsoft WebView2** — Microsoft. Embedded browser runtime/SDK.
- **NAudio 3.3.0** — MIT. Audio capture, mixing and playback.
- **Velopack 1.2.161** — MIT. Installer and auto-update framework.
- **Segoe UI Variable** — Microsoft (Windows system font).

## Plugins (downloaded separately, never bundled silently)

- **Brave adblock-rust 0.13.5** — MPL-2.0, Brave Software, Inc. Native
  ad/tracker blocking engine (our Rust bridge is in
  `native/xtreme_adblock_bridge`). Full MPL text:
  `packaging/third-party/MOZILLA-PUBLIC-LICENSE-2.0.txt`.
- **EasyList + EasyPrivacy** — filter lists from easylist.to, downloaded at
  runtime and cached locally. Notice:
  `packaging/third-party/EASYLIST-FILTER-LISTS-NOTICE.txt`.
- **AdBlock 6.52.0** — GPL-3.0, eyeo GmbH (AdBlock, Inc.).
- **AdGuard 5.5.3.42** — GPL-3.0, Adguard Software Ltd.
- **SponsorBlock 6.1.7** — GPL-3.0-or-later, Ajay Ramachandran (ajayyy).
- **DeArrow 2.3.12** — GPL-3.0, Ajay Ramachandran (ajayyy).
- **Return YouTube Dislike 4.1.7** — GPL-3.0, Anarios (Dmitry Selivanov)
  and contributors.
- **Downloads plugin** — packaging by X-TREME CORPORATION of
  **yt-dlp** (Unlicense, yt-dlp contributors) and an **FFmpeg LGPL build**
  (LGPL-3.0-or-later, FFmpeg project). The FFmpeg build is LGPL, not GPL;
  its license text ships inside the plugin package.
- **SFX packs** — per-pack license; only sounds we have the right to
  redistribute. No copyrighted sounds are bundled with the app.

## Driver

- **VB-CABLE** — VB-Audio Software, donationware. Full Setup can install it
  for audio sharing; please support the author at vb-audio.com. Notice:
  `packaging/third-party/VB-CABLE-NOTICE.txt`. The driver installer is
  signature- and thumbprint-verified before it runs.

## Service APIs (search/metadata only; playback stays with the service)

- **Audius** — free public API, no key.
- **Internet Archive** — free Advanced Search + Metadata APIs; per-item
  licenses are shown in the app.
- **Jamendo** — free API with a registered client_id, non-commercial
  terms; artist + Jamendo are credited and track pages are linked.
- YouTube, YouTube Music, Spotify, SoundCloud and Bandcamp are used only
  through their official web pages in the embedded browser. No scraping,
  no undocumented endpoints.

## AI noise reduction

- **RNNoise** — Xiph.Org Foundation, Mozilla, Jean-Marc Valin and
  contributors. BSD-3-Clause. Recurrent-neural-network noise suppression
  powering the app's AI noise reduction for microphone sharing. Built in CI
  from pinned upstream xiph/rnnoise v0.2 and shipped as `rnnoise.dll`
  beside the app (license text in `ThirdParty/RNNOISE-COPYING.txt` when
  included). If the DLL is absent, sharing still works with a silent
  internal safety fallback.
