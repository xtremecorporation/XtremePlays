# Plugin catalog

`catalog.json` is the curated plugin catalog the app fetches from
`raw.githubusercontent.com/xtremecorporation/XtremePlays/main/plugins/catalog.json`
(no GitHub API, no rate limit). The same file is embedded in the app as the
offline fallback, and CI validates it on every push
(`scripts/Validate-Catalog.ps1`).

Rules for every entry:

- `sha256` is mandatory and pinned here; the app verifies it before
  extraction and refuses to install without it.
- Packages are direct release assets:
  `github.com/xtremecorporation/XtremePlays/releases/download/<releaseTag>/<assetName>`.
- Browser extensions must declare `extensionId`.
- `pendingAsset: true` means the package is prepared and verified but not
  yet attached to its release; the app shows it as coming with the next
  release and will not try to install it. Flip it to `false` only after the
  asset is uploaded to that release tag.
- Categories: `Ad blockers`, `Extensions`, `Music`, `SFX`, `Tools`.
- Types: `browser-extension`, `native-adblock`, `sfx-pack`, `tool`.
  SFX packs use `manifest.json` inside the zip
  (`{"type":"sfx-pack","name":...,"sounds":[{"id","name","file","category","hotkey"}]}`).

## Adding an SFX pack (dynamic — no app update needed)

1. Make a zip containing `manifest.json` + sound files (mp3/wav):
   `{"type":"sfx-pack","name":"My Pack","sounds":[{"id":"laugh","name":"Laugh","file":"laugh.mp3","category":"Reaction"}]}`
2. Upload the zip as a release asset (any release tag).
3. Add one entry to `catalog.json` with `"category":"SFX"`, `"type":"sfx-pack"`,
   `"sfxCategory":"Natural|Gaming|Reaction|Bangla|Hindi|..."`, `releaseTag`,
   `assetName`, pinned `sha256`, `version`, `publisher`, `license`,
   `"pendingAsset": false`.
4. Commit `catalog.json` to `main`. The app syncs the live catalog on launch
   and via Refresh catalog; the pack appears under Plugins → SFX with its
   category filter chip, and Install downloads + installs it into the SFX board.

## Remote All-Services config (`services.json` — no app update needed)

YouTube, YouTube Music and Spotify are fixed in the app. Every other
service in All Services is driven by `plugins/services.json`, fetched raw
on launch from
`raw.githubusercontent.com/xtremecorporation/XtremePlays/main/plugins/services.json`
(no GitHub API, no rate limit). Edit the file, push to `main`, and users
get the change on next launch — no app release needed. Offline, the app
uses the last synced copy, then the copy bundled in the app.

Each entry in `services`:

- `id` — slug (`a-z`, `0-9`, `-`), unique; never `youtube`,
  `youtube-music` or `spotify` (fixed services ignore remote entries).
- `name` — display name (rename here).
- `tagline` — one short line under the name.
- `url` — home page, must be `https://`.
- `glyph` — short symbol (1–2 chars) shown in navigation.
- `enabled` — `false` hides the service without deleting the entry;
  removing the entry deletes it; adding an entry adds a new service.
- `hybrid` / `apiStatus` — optional display hints for API search support.

Order in the file is the order in the app, after the fixed three.
