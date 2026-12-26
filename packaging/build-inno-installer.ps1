param(
    [Parameter(Mandatory = $false)]
    [string]$AppSetupPath
)

# Builds the classic professional Full Setup (Inno Setup wizard) that
# wraps the Velopack installer + bundled VB-CABLE package. Velopack
# stays the update backend; see packaging/inno/XtremePlays.iss header.
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$driverPackage = Join-Path $PSScriptRoot 'third-party\VBCABLE_Driver_Pack45.zip'
$innoScript = Join-Path $PSScriptRoot 'inno\XtremePlays.iss'
$artifactDir = Join-Path $repoRoot 'artifacts'
$project = Join-Path $repoRoot 'src\XtremePlays.App\XtremePlays.App.csproj'
$projectMetadata = [xml](Get-Content -LiteralPath $project -Raw)
$version = [string]$projectMetadata.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Set a valid semantic version in the app project before packaging.' }

if ([string]::IsNullOrWhiteSpace($AppSetupPath)) {
    $AppSetupPath = Join-Path $artifactDir 'velopack\XtremePlays-win-Setup.exe'
}
$AppSetupPath = [IO.Path]::GetFullPath($AppSetupPath)
if (-not (Test-Path -LiteralPath $AppSetupPath -PathType Leaf)) {
    throw "The Velopack installer is missing: $AppSetupPath. Run publish-velopack.ps1, then vpk pack, or pass -AppSetupPath."
}
if (-not (Test-Path -LiteralPath $driverPackage)) { throw 'The official VB-CABLE package is missing.' }
$expectedDriverHash = 'B950E39F01AF1D04EA623C8F6D8EB9B6EA5C477C637295FABF20631C85116BFB'
$actualDriverHash = (Get-FileHash -LiteralPath $driverPackage -Algorithm SHA256).Hash
if ($actualDriverHash -ne $expectedDriverHash) { throw "The bundled VB-CABLE archive hash changed. Expected $expectedDriverHash; found $actualDriverHash." }
if (-not (Test-Path -LiteralPath $innoScript)) { throw "Inno Setup script is missing: $innoScript" }

# Inno Setup 6 ships preinstalled on GitHub windows-latest runners
# (iscc on PATH / Program Files (x86)\Inno Setup 6). Fall back to
# Chocolatey so the release never silently skips the installer.
function Find-Iscc {
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($candidate in @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 7\ISCC.exe"
    )) {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) { return $candidate }
    }
    return $null
}

$iscc = Find-Iscc
if (-not $iscc) {
    Write-Host 'Inno Setup not found; installing via Chocolatey...'
    choco install innosetup --no-progress -y
    if ($LASTEXITCODE -ne 0) { throw 'Chocolatey could not install Inno Setup.' }
    $iscc = Find-Iscc
}
if (-not $iscc) { throw 'Inno Setup compiler (ISCC.exe) not found after install attempt.' }
$isccVersion = (Get-Item -LiteralPath $iscc).VersionInfo.FileVersion
Write-Host "Using Inno Setup compiler: $iscc (version $isccVersion)"

# Regression guards for the 3.0.5 uninstaller bug: Velopack Setup
# replaces the whole target folder, so its payload must run at
# ssInstall (before Inno writes unins000.* into {app}), never at
# ssPostInstall, and Inno's uninstaller registration must stay
# explicit. Fail the build rather than ship a setup whose Control
# Panel entry points at a missing uninstaller.
$issText = Get-Content -LiteralPath $innoScript -Raw
foreach ($required in @(
    'Uninstallable=yes',
    'CreateUninstallRegKey=yes',
    'UninstallFilesDir={app}',
    'CurStep = ssInstall',
    'ExtractTemporaryFile(''XtremePlays-Velopack-Setup.exe'')',
    'VerifyUninstallerRegistered'
)) {
    if (-not $issText.Contains($required)) {
        throw "Inno script regression: missing '$required'. See the ordering warning in XtremePlays.iss."
    }
}
if ($issText -match '(?s)ssPostInstall.{0,400}InstallAppPayload') {
    throw 'Inno script regression: Velopack payload must not run at ssPostInstall (it deletes unins000.exe). See XtremePlays.iss header.'
}

New-Item -ItemType Directory -Path $artifactDir -Force | Out-Null
$outputExe = Join-Path $artifactDir "XtremePlays-$version-Full-Setup.exe"
if (Test-Path -LiteralPath $outputExe) { Remove-Item -LiteralPath $outputExe -Force }

& $iscc `
    "/DAppVersion=$version" `
    "/DVelopackSetupPath=$AppSetupPath" `
    "/DDriverPackagePath=$driverPackage" `
    "/DOutputDir=$artifactDir" `
    $innoScript
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed with exit code $LASTEXITCODE." }
if (-not (Test-Path -LiteralPath $outputExe -PathType Leaf)) {
    throw "Inno Setup finished without producing $outputExe."
}

$signature = Get-AuthenticodeSignature -LiteralPath $outputExe
if ($signature.Status -ne 'NotSigned') { throw "Unexpected setup signature state: $($signature.Status)." }
$file = Get-Item -LiteralPath $outputExe
Write-Host "Classic Full Setup created: $($file.FullName)"
Write-Host "Size: $([Math]::Round($file.Length / 1MB, 1)) MB"
Write-Host 'The setup is unsigned. Windows SmartScreen may show a warning.'
