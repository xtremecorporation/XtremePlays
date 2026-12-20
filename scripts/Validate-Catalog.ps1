# Validates plugins/catalog.json with the same rules the app enforces, so a
# broken catalog fails CI instead of silently falling back in the app.
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$catalogPath = Join-Path $repoRoot 'plugins\catalog.json'
$catalog = Get-Content -LiteralPath $catalogPath -Raw | ConvertFrom-Json
if ($catalog.schemaVersion -ne 1) { throw 'catalog schemaVersion must be 1' }
$categories = @('Ad blockers', 'Extensions', 'Music', 'SFX', 'Tools')
$types = @('browser-extension', 'native-adblock', 'sfx-pack', 'tool')
$ids = @{}
foreach ($plugin in $catalog.plugins) {
    if ([string]::IsNullOrWhiteSpace($plugin.id)) { throw 'plugin with empty id' }
    if ($ids.ContainsKey($plugin.id)) { throw "duplicate plugin id $($plugin.id)" }
    $ids[$plugin.id] = $true
    if ($categories -notcontains $plugin.category) { throw "$($plugin.id): bad category $($plugin.category)" }
    if ($types -notcontains $plugin.type) { throw "$($plugin.id): bad type $($plugin.type)" }
    if ([string]::IsNullOrWhiteSpace($plugin.version)) { throw "$($plugin.id): missing version" }
    if ($plugin.type -eq 'browser-extension' -and [string]::IsNullOrWhiteSpace($plugin.extensionId)) {
        throw "$($plugin.id): browser-extension missing extensionId"
    }
    if (-not $plugin.pendingAsset) {
        if ($plugin.sha256 -notmatch '^[0-9A-Fa-f]{64}$') { throw "$($plugin.id): missing/invalid sha256" }
        if ([string]::IsNullOrWhiteSpace($plugin.assetName) -and [string]::IsNullOrWhiteSpace($plugin.packageUrl)) {
            throw "$($plugin.id): no assetName/packageUrl"
        }
        if (-not [string]::IsNullOrWhiteSpace($plugin.assetName) -and [string]::IsNullOrWhiteSpace($plugin.releaseTag)) {
            throw "$($plugin.id): assetName without releaseTag"
        }
    }
}
Write-Host "Catalog OK: $($catalog.plugins.Count) plugins."
