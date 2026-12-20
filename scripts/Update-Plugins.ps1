<#
.SYNOPSIS
  X-TREME PLAY'S plugin auto-update checker/packer.

.DESCRIPTION
  Checks upstream for newer versions of the curated third-party plugins
  (AdBlock, AdGuard, Brave adblock engine). If - and only if - a newer
  upstream version exists, it packs it, uploads the zip as a GitHub release
  asset, and only then updates plugins/catalog.json (version, assetName,
  releaseTag, sha256, updatedAt).

  Safety rules (do not weaken):
    * No upstream change        -> exits 0, changes nothing.
    * Any failure at any step   -> catalog.json is NOT touched, exit 1.
      (An already-uploaded asset may be left orphaned; that is harmless -
      the next run re-detects the update and reuses the asset if its
      SHA-256 matches.)
    * Never downgrades: upstream must be strictly newer than the catalog.
    * Extension zips must contain exactly one manifest.json whose version
      matches the upstream version, or the run fails before upload.
    * The catalog is written once, at the very end, after every upload
      has succeeded.

  Run by .github/workflows/plugin-autoupdate.yml on a daily schedule.
  Can also be run manually:  pwsh scripts/Update-Plugins.ps1 -DryRun

.PARAMETER DryRun
  Check upstream and report what would change. Downloads nothing,
  uploads nothing, edits nothing.

.PARAMETER CatalogPath
  Path to catalog.json. Default: plugins/catalog.json (repo root relative).

.PARAMETER PluginReleaseTag
  Release tag that receives plugin assets. Default: "plugins" (a rolling
  release kept separate from app releases, so auto-updates never mutate an
  app release). Created automatically if missing. NOTE: this is a proposal;
  see NOTES.md for the decision Rayhan still owns.

.NOTES
  Requires: PowerShell 7+, gh CLI authenticated (GH_TOKEN in Actions),
  and - only when the Brave engine updates - a Rust toolchain with the
  x86_64-pc-windows-msvc target to rebuild native/xtreme_adblock_bridge.
#>
[CmdletBinding()]
param(
    [switch]$DryRun,
    [string]$CatalogPath = "plugins/catalog.json",
    [string]$PluginReleaseTag = "plugins",
    [string]$Repo = "xtremecorporation/XtremePlays"
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

# ---------------------------------------------------------------------------
# Upstream configuration. AssetPattern is matched against the upstream
# release's asset names; if nothing matches, the run FAILS SAFE (catalog
# untouched) so a human can adjust the pattern - it never guesses.
# TODO(verify): confirm the real upstream asset names for AdBlock/AdGuard
# releases before enabling the schedule (see NOTES.md).
# ---------------------------------------------------------------------------
$Upstreams = @(
    @{
        Id           = "adblock"
        Kind         = "github-release"
        UpstreamRepo = "betafish-inc/adblock-releases"
        AssetPattern = "*.zip"
        AssetName    = { param($v) "XtremePlays-Plugin-AdBlock-$v.zip" }
    },
    @{
        Id           = "adguard"
        Kind         = "github-release"
        UpstreamRepo = "AdguardTeam/AdguardBrowserExtension"
        AssetPattern = "*chrome*.zip"
        AssetName    = { param($v) "XtremePlays-Plugin-AdGuard-$v.zip" }
    },
    @{
        Id           = "brave-adblock-engine"
        Kind         = "crates-io"
        Crate        = "adblock"
        AssetName    = { param($v) "XtremePlays-Plugin-BraveAdblock-$v.zip" }
    }
)

function Write-Step([string]$Message) { Write-Host "==> $Message" }

function Compare-Version([string]$A, [string]$B) {
    # Returns 1 if A > B, -1 if A < B, 0 if equal. Handles 3- and 4-part
    # numeric versions (e.g. AdGuard 5.5.3.42). Non-numeric parts fail safe.
    $pa = $A.TrimStart('v') -split '\.'
    $pb = $B.TrimStart('v') -split '\.'
    $len = [Math]::Max($pa.Count, $pb.Count)
    for ($i = 0; $i -lt $len; $i++) {
        $na = if ($i -lt $pa.Count) { [int]$pa[$i] } else { 0 }
        $nb = if ($i -lt $pb.Count) { [int]$pb[$i] } else { 0 }
        if ($na -ne $nb) { return [Math]::Sign($na - $nb) }
    }
    return 0
}

function Get-GitHubLatestRelease([string]$UpstreamRepo) {
    $headers = @{ "Accept" = "application/vnd.github+json"; "User-Agent" = "XtremePlays-PluginAutoUpdate" }
    if ($env:GH_TOKEN) { $headers["Authorization"] = "Bearer $env:GH_TOKEN" }
    return Invoke-RestMethod -Uri "https://api.github.com/repos/$UpstreamRepo/releases/latest" -Headers $headers
}

function Get-CrateLatestVersion([string]$Crate) {
    $headers = @{ "User-Agent" = "XtremePlays-PluginAutoUpdate (github.com/$Repo)" }
    $info = Invoke-RestMethod -Uri "https://crates.io/api/v1/crates/$Crate" -Headers $headers
    return [string]$info.crate.max_stable_version
}

function Assert-ExtensionZip([string]$ZipPath, [string]$ExpectedVersion) {
    # Exactly one manifest.json, and its version must match upstream.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        $manifests = @($zip.Entries | Where-Object { $_.Name -eq "manifest.json" })
        if ($manifests.Count -ne 1) {
            throw "Expected exactly 1 manifest.json in $ZipPath, found $($manifests.Count). Refusing to publish."
        }
        $reader = [System.IO.StreamReader]::new($manifests[0].Open())
        try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        if ([string]$manifest.version -ne $ExpectedVersion) {
            throw "manifest.json version '$($manifest.version)' != upstream version '$ExpectedVersion'. Refusing to publish."
        }
    }
    finally { $zip.Dispose() }
}

function Build-BraveEngineZip([string]$Version, [string]$OutZip) {
    # Bump the adblock crate in the native bridge, rebuild, zip the DLL
    # together with the third-party notices. The Cargo.toml/Cargo.lock
    # change is committed by the workflow alongside the catalog.
    $cargoToml = "native/xtreme_adblock_bridge/Cargo.toml"
    if (-not (Test-Path $cargoToml)) { throw "Missing $cargoToml - cannot rebuild Brave engine." }
    if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) { throw "cargo not found - cannot rebuild Brave engine." }

    $toml = Get-Content $cargoToml -Raw
    $updated = $toml -replace '(?m)^(\s*adblock\s*=\s*\{[^}]*version\s*=\s*")[^"]+(")', "`${1}$Version`${2}"
    if ($updated -eq $toml) {
        $updated = $toml -replace '(?m)^(\s*adblock\s*=\s*")[^"]+(")', "`${1}$Version`${2}"
    }
    if ($updated -eq $toml) { throw "Could not find adblock crate version in $cargoToml. Refusing to guess." }
    Set-Content -Path $cargoToml -Value $updated -NoNewline

    Push-Location "native/xtreme_adblock_bridge"
    try {
        cargo build --release --target x86_64-pc-windows-msvc
        if ($LASTEXITCODE -ne 0) { throw "cargo build failed ($LASTEXITCODE)." }
    }
    finally { Pop-Location }

    $dll = Get-ChildItem "native/xtreme_adblock_bridge/target/x86_64-pc-windows-msvc/release" -Filter "*.dll" |
        Select-Object -First 1
    if (-not $dll) { throw "Brave engine DLL not found after build." }

    $stage = Join-Path ([System.IO.Path]::GetTempPath()) "xtp-brave-$Version"
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    New-Item -ItemType Directory -Path $stage | Out-Null
    Copy-Item $dll.FullName $stage
    foreach ($notice in @("packaging/third-party/BRAVE-NOTICE.txt", "packaging/third-party/MPL-2.0.txt")) {
        if (Test-Path $notice) { Copy-Item $notice $stage }
    }
    Compress-Archive -Path "$stage/*" -DestinationPath $OutZip -Force
}

# ---------------------------------------------------------------------------
# Main
# ---------------------------------------------------------------------------
if (-not (Test-Path $CatalogPath)) { throw "Catalog not found: $CatalogPath" }
$catalog = Get-Content $CatalogPath -Raw | ConvertFrom-Json
$workDir = Join-Path ([System.IO.Path]::GetTempPath()) "xtp-plugin-autoupdate"
if (Test-Path $workDir) { Remove-Item $workDir -Recurse -Force }
New-Item -ItemType Directory -Path $workDir | Out-Null

$pendingUpdates = @()   # applied to the catalog only after ALL uploads succeed

foreach ($upstream in $Upstreams) {
    $entry = $catalog.plugins | Where-Object { $_.id -eq $upstream.Id } | Select-Object -First 1
    if (-not $entry) { throw "Catalog has no entry with id '$($upstream.Id)'. Refusing to continue." }
    if ($entry.PSObject.Properties.Name -contains "pendingAsset" -and $entry.pendingAsset) {
        Write-Step "$($upstream.Id): pendingAsset=true in catalog, skipping auto-update."
        continue
    }

    # --- discover upstream version -------------------------------------
    $release = $null
    if ($upstream.Kind -eq "github-release") {
        $release = Get-GitHubLatestRelease $upstream.UpstreamRepo
        $upstreamVersion = ([string]$release.tag_name).TrimStart('v')
    }
    else {
        $upstreamVersion = Get-CrateLatestVersion $upstream.Crate
    }

    $cmp = Compare-Version $upstreamVersion ([string]$entry.version)
    if ($cmp -eq 0) { Write-Step "$($upstream.Id): up to date ($($entry.version))."; continue }
    if ($cmp -lt 0) { Write-Step "$($upstream.Id): upstream $upstreamVersion is OLDER than catalog $($entry.version); not downgrading."; continue }

    Write-Step "$($upstream.Id): update available $($entry.version) -> $upstreamVersion"
    if ($DryRun) {
        $pendingUpdates += @{ Id = $upstream.Id; Version = $upstreamVersion }
        continue
    }

    # --- obtain + validate the package ---------------------------------
    $assetName = & $upstream.AssetName $upstreamVersion
    $zipPath = Join-Path $workDir $assetName

    if ($upstream.Kind -eq "github-release") {
        $asset = @($release.assets | Where-Object { $_.name -like $upstream.AssetPattern }) | Select-Object -First 1
        if (-not $asset) {
            throw "$($upstream.Id): no upstream asset matches '$($upstream.AssetPattern)' in $($upstream.UpstreamRepo) $($release.tag_name). Catalog untouched; a human must check the upstream release layout."
        }
        Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $zipPath
        Assert-ExtensionZip $zipPath $upstreamVersion
    }
    else {
        Build-BraveEngineZip $upstreamVersion $zipPath
    }

    $sha256 = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()

    # --- upload (before any catalog change) -----------------------------
    # Ensure the rolling plugin release exists.
    gh release view $PluginReleaseTag --repo $Repo *> $null
    if ($LASTEXITCODE -ne 0) {
        gh release create $PluginReleaseTag --repo $Repo `
            --title "Plugin packages" `
            --notes "Curated third-party plugin packages for X-TREME PLAY'S. See NOTICE.md for credits and licenses."
        if ($LASTEXITCODE -ne 0) { throw "Could not create release '$PluginReleaseTag'." }
    }
    # No --clobber: asset names contain the version, so an existing asset
    # with this name must be the same package. If upload fails because it
    # already exists, verify by re-downloading and comparing hashes.
    gh release upload $PluginReleaseTag $zipPath --repo $Repo
    if ($LASTEXITCODE -ne 0) {
        $verifyDir = Join-Path $workDir "verify-$($upstream.Id)"
        New-Item -ItemType Directory -Path $verifyDir | Out-Null
        gh release download $PluginReleaseTag --repo $Repo --pattern $assetName --dir $verifyDir
        if ($LASTEXITCODE -ne 0) { throw "$($upstream.Id): upload failed and existing asset could not be verified. Catalog untouched." }
        $existingSha = (Get-FileHash (Join-Path $verifyDir $assetName) -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($existingSha -ne $sha256) {
            throw "$($upstream.Id): asset '$assetName' already exists with a DIFFERENT hash. Refusing to overwrite. Catalog untouched."
        }
        Write-Step "$($upstream.Id): asset already uploaded with matching hash, reusing."
    }

    $pendingUpdates += @{
        Id         = $upstream.Id
        Version    = $upstreamVersion
        AssetName  = $assetName
        ReleaseTag = $PluginReleaseTag
        Sha256     = $sha256
    }
}

# ---------------------------------------------------------------------------
# Apply catalog changes - only now, after every upload succeeded.
# ---------------------------------------------------------------------------
if ($pendingUpdates.Count -eq 0) {
    Write-Step "No plugin updates. Nothing changed."
    if ($env:GITHUB_OUTPUT) { "changed=false" | Out-File $env:GITHUB_OUTPUT -Append }
    exit 0
}

if ($DryRun) {
    Write-Step "Dry run: would update: $($pendingUpdates.Id -join ', '). Nothing changed."
    if ($env:GITHUB_OUTPUT) { "changed=false" | Out-File $env:GITHUB_OUTPUT -Append }
    exit 0
}

foreach ($update in $pendingUpdates) {
    $entry = $catalog.plugins | Where-Object { $_.id -eq $update.Id } | Select-Object -First 1
    $entry.version = $update.Version
    $entry.assetName = $update.AssetName
    $entry.releaseTag = $update.ReleaseTag
    if ($entry.PSObject.Properties.Name -contains "sha256") { $entry.sha256 = $update.Sha256 }
    else { $entry | Add-Member -NotePropertyName sha256 -NotePropertyValue $update.Sha256 }
}
$catalog.updatedAt = (Get-Date -Format "yyyy-MM-dd")

# Write via temp file + move so a crash mid-write cannot corrupt the catalog.
$tmpCatalog = "$CatalogPath.tmp"
$catalog | ConvertTo-Json -Depth 20 | Set-Content $tmpCatalog -Encoding utf8NoBOM
Move-Item $tmpCatalog $CatalogPath -Force

Write-Step "Catalog updated: $($pendingUpdates.Id -join ', ')"
if ($env:GITHUB_OUTPUT) {
    "changed=true" | Out-File $env:GITHUB_OUTPUT -Append
    "updated=$($pendingUpdates.Id -join ',')" | Out-File $env:GITHUB_OUTPUT -Append
}
exit 0
