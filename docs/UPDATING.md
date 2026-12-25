# Updating X-TREME PLAY'S — maintainer guide

Simple guide for shipping small updates. Most changes do **not** need a new
app version — see the dynamic edits at the bottom first.

## How the automation works

| Workflow | File | Runs when | What it does |
|---|---|---|---|
| **Windows build (CI)** | `.github/workflows/ci.yml` | Push to `main`, pull request to `main`, or manual run | Validates `plugins/catalog.json`, builds the Brave adblock engine, builds the App, compile-checks Setup with placeholder payloads. Read-only permissions. |
| **Build and publish Windows release** | `.github/workflows/release.yml` | Push of a tag like `v3.0.5` | Validates catalog, checks tag = project versions, builds everything, packs Velopack update packages (with delta from the previous release), builds the classic Inno Setup Full Setup (VB-CABLE component inside), uploads a draft release, attaches the AdBlock/AdGuard/Brave plugin packages, then publishes the release. |

Users update through Velopack's direct download path
(`releases/latest/download/`) — no GitHub API, no rate limit. The plugin
catalog, SFX packs and All-Services list sync from raw files on `main`.

## Ship a small app update (example: 3.0.4 → 3.0.5)

1. **Make the change** and test the app locally:
   `dotnet build src/XtremePlays.App/XtremePlays.App.csproj -c Release -r win-x64`
2. **Bump the version everywhere it appears** (checklist below). The release
   workflow fails on purpose if the tag and project versions do not match.
3. **Add a CHANGELOG section** at the top of `CHANGELOG.md` headed exactly
   `## 3.0.5` — the release workflow copies that section as the release notes
   and fails if it is missing.
4. **Commit and push to `main`.** CI runs automatically — wait for it to go
   green (Actions tab).
5. **Tag and push the tag:**
   ```powershell
   git tag v3.0.5
   git push origin v3.0.5
   ```
6. **Watch the release workflow** (Actions tab). It publishes the release by
   itself: Velopack feed (`RELEASES`, `releases.win.json`, full + delta
   nupkg), `XtremePlays-win-Setup.exe`, `XtremePlays-<version>-Full-Setup.exe`,
   and the AdBlock/AdGuard/Brave plugin packages.
7. **Upload any manual plugin assets** the catalog points at this release
   (see below), then verify the release page and test one real install/update.

That's it — installed apps pick the update up automatically.

### Version bump checklist

Update **all** of these to the new version:

- [ ] `src/XtremePlays.App/XtremePlays.App.csproj` — `Version`, `AssemblyVersion`, `FileVersion`
- [ ] `src/XtremePlays.Setup/XtremePlays.Setup.csproj` — `Version`, `AssemblyVersion`, `FileVersion`
- [ ] `src/XtremePlays.App/Views/ShellWindow.xaml` — window title + sidebar version text
- [ ] `src/XtremePlays.App/Views/ShellWindow.xaml.cs` — About caption
- [ ] `src/XtremePlays.App/Views/ShellWindow.Settings.cs` — current-version text + About hero
- [ ] `src/XtremePlays.App/Views/ShellWindow.Home.cs` — "NEW IN x.y.z" chip (only when it changes)
- [ ] `src/XtremePlays.Setup/MainWindow.xaml` — setup title + version text
- [ ] User-Agent strings: `MusicApiService.cs`, `PluginCatalogService.cs`, `PluginPackageInstaller.cs`, `DeveloperPhotoService.cs` (in `src/XtremePlays.App/Services/`)
- [ ] Fallback version strings: `UpdateService.cs`, `src/XtremePlays.Setup/MainWindow.xaml.cs`
- [ ] `CHANGELOG.md` — new `## x.y.z` section at the top (required by the release workflow)
- [ ] `README.md` — title, download link and version mentions
- [ ] `NOTICE.md` — title version
- [ ] `plugins/catalog.json` — only if plugin assets move to the new release tag (update `releaseTag`; keep `sha256` pinned to the exact asset bytes)

Quick check before tagging — search the repo for the old version number and
make sure nothing stale remains (ignore `backup*/` folders and old CHANGELOG
sections):

```powershell
git grep -n "3.0.0" -- ':!backup*'
```

## Plugin asset upload (manual packs)

The release workflow attaches AdBlock, AdGuard and Brave automatically.
SponsorBlock, Return YouTube Dislike, DeArrow and Music Downloader packs are
uploaded **manually right after the release publishes**:

1. Open the release on GitHub → **Edit release**.
2. Attach the prepared zips (exact names from `plugins/catalog.json`
   `assetName`, e.g. `XtremePlays-Plugin-SponsorBlock-6.1.7.zip`).
3. Save. Verify each asset is listed as uploaded.

Rules that keep installs working:

- The catalog `sha256` must match the **exact bytes** of the uploaded zip.
  If you rebuild a pack, recompute the hash and update the catalog in the
  same change. Never re-upload different bytes under the same name without
  updating the hash.
- `releaseTag` in the catalog must be the tag the asset is attached to.
- Keep `pendingAsset: true` until the asset is actually uploaded; flip it to
  `false` only after. The app shows an honest "not published yet" message
  while it is pending.
- CI (`scripts/Validate-Catalog.ps1`) validates the catalog on every push —
  a broken catalog fails CI instead of silently breaking in the app.

## Dynamic edits — no release needed

These sync to users on next launch (or **Refresh catalog**) just by pushing
to `main`. CI still validates the catalog.

### Add/update a plugin or SFX pack

Edit `plugins/catalog.json` (format: `plugins/README.md`). For an SFX pack:
zip with `manifest.json` + sounds → upload as a release asset → add the
catalog entry with `category: "SFX"`, `type: "sfx-pack"`, `sfxCategory`,
`releaseTag`, `assetName`, pinned `sha256`, `version`, `publisher`,
`license`, `pendingAsset: false` → push to `main`. The pack appears under
Plugins → SFX automatically. Only publish sounds/tools you have the right to
redistribute, and credit them in `NOTICE.md`.

### Change the All-Services list

Edit `plugins/services.json`: add/remove/rename services, change `url`, or
set `"enabled": false` to hide one. YouTube, YouTube Music and Spotify are
fixed in the app and must not be listed. URLs must be `https://`. Push to
`main` — users get it on next launch.

### Docs-only changes

README/docs edits just go to `main`; CI runs, no tag, no release.

## Branch protection (recommendation only — not enabled)

Not enabled on purpose: protection rules could block the owner's direct
pushes and the one-command publish flow. If the team grows, consider a
light-touch setup later: require the **Windows build** CI check on pull
requests to `main`, while still allowing the owner to push directly and to
push release tags. Revisit only when outside contributors arrive.

## Release checklist (copy-paste)

- [ ] Change tested locally
- [ ] Version bumped everywhere (checklist above)
- [ ] `CHANGELOG.md` has the new `## x.y.z` section
- [ ] Pushed to `main`, CI green
- [ ] Tag `vx.y.z` pushed, release workflow green
- [ ] Manual plugin assets uploaded, names + SHA-256 match the catalog
- [ ] Release page verified (Full Setup, Velopack feed, plugins)
- [ ] One real install/update tested
- [ ] Product page version updated if needed (separate project — confirm first)


## Installer (classic Inno Setup wizard)

Full Setup is a classic Inno Setup wizard (`packaging/inno/XtremePlays.iss`,
built by `packaging/build-inno-installer.ps1`): welcome, agreement,
components (app + optional VB-CABLE), shortcut ticks, install location,
progress, finish. It runs the Velopack `Setup.exe --silent --installto
<chosen folder>` inside, so the installed layout (`Update.exe`,
`current\`, launcher) and auto-updates are exactly Velopack's — never
replace that with a plain file copy, or updates break. The registered
uninstaller is Inno's (tick options for settings/downloads/driver, all
unticked by default; thank-you page after uninstall); it runs
`Update.exe uninstall --silent` first. Existing installs keep updating
through Velopack and only get the new uninstaller on a fresh Full Setup
install. Silent deployment: `XtremePlays-<version>-Full-Setup.exe
/VERYSILENT` (add `/SUPPRESSMSGBOXES` if needed). The old WPF Setup
project remains in the repo for reference/compile-check but is no
longer shipped. Setup is unsigned, so SmartScreen may warn.
