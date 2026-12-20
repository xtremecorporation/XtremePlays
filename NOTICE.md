# Third-Party Notices & Credits — X-TREME PLAY'S

X-TREME PLAY'S is built on the work of many open-source projects and
third-party tools. This file credits every one of them: what it is, where
it comes from, its license, and what we use it for. Their licenses remain
in full effect; nothing here relicenses their work. License texts shipped
with the app/packages take precedence over this summary.

> Status key: **Shipped** = in the app today. **Plugin** = optional,
> user-installed from the Plugins window. **Planned** = proposed in
> `catalog-proposal.json`, not shipped yet (`pendingAsset: true`).

---

## App framework & runtime

### Microsoft Edge WebView2 — Shipped
- **Source:** https://developer.microsoft.com/microsoft-edge/webview2/
- **License:** Microsoft WebView2 SDK license (BSD-3-Clause form, in the
  NuGet package); the Evergreen Runtime itself is under Microsoft's
  runtime terms.
- **Used for:** the embedded browser that shows YouTube, YouTube Music,
  Spotify and other sites inside the app (SDK 1.0.4258.31).

### NAudio — Shipped
- **Source:** https://github.com/naudio/NAudio
- **License:** MIT (Copyright © Mark Heath and contributors)
- **Used for:** WASAPI audio capture/mixing/playback behind Audio Sharing
  (3.3.0).

### Velopack — Shipped
- **Source:** https://github.com/velopack/velopack
- **License:** MIT
- **Used for:** installer and automatic app updates from GitHub releases
  (1.2.161).

### VB-CABLE Virtual Audio Device — Shipped (Full Setup)
- **Source:** https://vb-cable.com/ — licensing:
  https://vb-audio.com/Services/licensing.htm
- **License:** Donationware by VB-Audio Software (V. Burel). "VB-CABLE is
  a donationware, all participations are welcome." Redistribution terms
  are on VB-Audio's licensing page; if you find it useful, please support
  its author.
- **Used for:** the virtual audio cable that carries mixed voice+music
  into Discord/WhatsApp/etc. as a microphone (driver pack 45, installed
  only by the Full Setup, with the driver's own signed installer).

---

## Ad blocking

### Brave adblock-rust engine — Plugin (native-adblock)
- **Source:** https://github.com/brave/adblock-rust
  (crate: https://crates.io/crates/adblock)
- **License:** Mozilla Public License 2.0 (MPL-2.0)
- **Used for:** native network-level ad/tracker blocking inside the app,
  via our small Rust bridge (`native/xtreme_adblock_bridge`). Currently
  crate version 0.13.5, used unmodified.

### EasyList & EasyPrivacy filter lists — Shipped (downloaded at runtime)
- **Source:** https://easylist.to/ (https://github.com/easylist/easylist)
- **License:** Dual-licensed GPL-3.0-or-later / CC BY-SA 3.0, at your
  option (The EasyList authors).
- **Used for:** the ad/tracker filter rules the Brave engine applies.
  Lists are downloaded from easylist.to and cached locally; they are not
  bundled in the app.

### AdBlock — Plugin (browser-extension)
- **Source:** https://github.com/betafish-inc/adblock-releases
  (publisher: eyeo GmbH / AdBlock, Inc.)
- **License:** GPL-3.0 (browser extension)
- **Used for:** optional ad/pop-up blocking extension in the in-app
  browser. Catalog version 6.52.0.

### AdGuard Browser Extension — Plugin (browser-extension)
- **Source:** https://github.com/AdguardTeam/AdguardBrowserExtension
- **License:** GPL-3.0
- **Used for:** optional ad/tracker/annoyance blocking extension in the
  in-app browser. Catalog version 5.5.3.42.

---

## YouTube extensions (proposed)

### SponsorBlock — Planned plugin
- **Source:** https://github.com/ajayyy/SponsorBlock
- **License:** GPL-3.0-or-later. The crowdsourced segment database/API it
  queries at runtime is operated by the SponsorBlock project
  (https://sponsor.ajay.app) under its own database/API license.
- **Used for:** skipping sponsor/intro/outro segments in YouTube videos.

### Return YouTube Dislike — Planned plugin
- **Source:** https://github.com/Anarios/return-youtube-dislike
- **License:** GPL-3.0. Dislike counts come from the project's API
  (returnyoutubedislikeapi.com) under its attribution/rate-limit terms.
- **Used for:** showing dislike counts on YouTube videos again.

### DeArrow — Planned plugin
- **Source:** https://github.com/ajayyy/DeArrow
- **License:** GPL-3.0 (built on the SponsorBlock base; logo based on
  Twemoji, CC-BY 4.0).
- **Used for:** replacing clickbait YouTube titles/thumbnails with
  crowdsourced accurate ones.

---

## Downloads tool (proposed)

### yt-dlp — Planned plugin (Tools)
- **Source:** https://github.com/yt-dlp/yt-dlp
- **License:** The Unlicense (public-domain dedication). The packaged
  yt-dlp executable also bundles third-party components (e.g. Python,
  PSF-2.0) under their own licenses; their notices ship inside the tool
  payload.
- **Used for:** downloading music/video the user has the right to
  download, for offline playback in the Downloads section. Run as a
  separate process, never linked into the app.

### FFmpeg — Planned plugin (Tools)
- **Source:** https://ffmpeg.org
- **License:** FFmpeg core is LGPL-2.1-or-later; a Windows build that
  enables GPL components (e.g. libx264) is GPL-2.0-or-later / GPL-3.0.
  The exact build we ship, its license, and the corresponding source
  offer will be recorded here and inside the tool payload before release.
- **Used for:** merging downloaded streams and extracting/converting
  audio. Run as a separate process (`ffmpeg.exe`), never linked into
  the app.

---

## SFX packs (proposed)

SFX packs are published by X-TREME CORPORATION / moderators as separate
plugin packages. Each pack carries its own `sfx-pack.json` manifest
stating the pack's author and the license of its sounds. Only sounds we
have the right to redistribute will be published; no copyrighted meme
sounds are bundled with the app.

---

*Found a missing or wrong credit? Please open an issue:
https://github.com/xtremecorporation/XtremePlays/issues*
