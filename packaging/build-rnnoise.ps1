# Build rnnoise.dll (RNNoise AI noise reduction) from pinned upstream.
#
# Upstream: https://github.com/xiph/rnnoise tag v0.2
#   (commit 904a876dce1f9ab8860c0a5000ed151f9f6eef58, verified via GitHub API).
# v0.2 has no CMakeLists (autotools only), so the library sources listed in
# its Makefile.am (RNNOISE_SOURCES, no x86 RTCD) are compiled directly with
# MSVC cl /LD. The default model weights are NOT in the git tree:
# src/rnnoise_data.c/.h come from the model tarball that upstream's
# download_model.sh fetches from media.xiph.org (model_version pinned below).
#
# Output: artifacts/rnnoise/rnnoise.dll (+ RNNOISE-COPYING.txt license).
# This script is best-effort in CI (continue-on-error): if it fails, the app
# still ships and silently uses its internal safety fallback at runtime.
$ErrorActionPreference = 'Stop'

$rnnoiseRef = 'v0.2'
$rnnoiseCommit = '904a876dce1f9ab8860c0a5000ed151f9f6eef58'
$modelVersion = '0b50c45'

$repoRoot = Split-Path -Parent $PSScriptRoot
$outputDir = Join-Path $repoRoot 'artifacts\rnnoise'
$workDir = Join-Path ([IO.Path]::GetTempPath()) "xtremeplays-rnnoise-$PID"
$srcDir = Join-Path $workDir 'rnnoise'

try {
    if (Test-Path -LiteralPath $workDir) { Remove-Item -LiteralPath $workDir -Recurse -Force }
    New-Item -ItemType Directory -Path $workDir -Force | Out-Null

    git clone --depth 1 --branch $rnnoiseRef https://github.com/xiph/rnnoise.git $srcDir
    if ($LASTEXITCODE -ne 0) { throw "git clone of xiph/rnnoise $rnnoiseRef failed." }
    $head = (git -C $srcDir rev-parse HEAD).Trim()
    if ($head -ne $rnnoiseCommit) { throw "rnnoise $rnnoiseRef resolved to $head, expected pinned $rnnoiseCommit." }

    $repoModelVersion = (Get-Content -LiteralPath (Join-Path $srcDir 'model_version') -Raw).Trim()
    if ($repoModelVersion -ne $modelVersion) {
        throw "rnnoise model_version is $repoModelVersion, expected pinned $modelVersion."
    }
    $modelTarball = Join-Path $workDir "rnnoise_data-$modelVersion.tar.gz"
    Invoke-WebRequest -Uri "https://media.xiph.org/rnnoise/models/rnnoise_data-$modelVersion.tar.gz" -OutFile $modelTarball
    tar -xzf $modelTarball -C $srcDir
    if ($LASTEXITCODE -ne 0) { throw 'Extracting the RNNoise model tarball failed.' }
    if (-not (Test-Path -LiteralPath (Join-Path $srcDir 'src\rnnoise_data.c'))) {
        throw 'Model tarball did not provide src/rnnoise_data.c.'
    }

    # Locate MSVC (cl.exe) through vswhere + VsDevCmd, x64 host/target.
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) { throw 'vswhere.exe not found; Visual Studio C++ tools are required.' }
    $vsInstall = (& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($vsInstall)) { throw 'No Visual Studio install with VC x64 tools found.' }
    $vsDevCmd = Join-Path $vsInstall 'Common7\Tools\VsDevCmd.bat'

    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
    $objDir = Join-Path $workDir 'obj'
    New-Item -ItemType Directory -Path $objDir -Force | Out-Null
    $dllPath = Join-Path $outputDir 'rnnoise.dll'

    # Library sources from upstream Makefile.am RNNOISE_SOURCES (v0.2).
    # Excluded on purpose: dump_features/dump_rnnoise_tables/write_weights
    # (training tools) and src/x86/* RTCD (runtime dispatch); the scalar/SSE2
    # path in vec_avx.h is used instead so the DLL runs on any x64 CPU.
    # OPUS_X86_MAY_HAVE_SSE/SSE2 are required: without them vec.h falls back
    # to a scalar path that includes os_support.h, which is not in the repo.
    # /MT links the CRT statically so users need no VC++ redistributable.
    $sources = @(
        'src\denoise.c', 'src\rnn.c', 'src\pitch.c', 'src\kiss_fft.c',
        'src\celt_lpc.c', 'src\nnet.c', 'src\nnet_default.c',
        'src\parse_lpcnet_weights.c', 'src\rnnoise_data.c', 'src\rnnoise_tables.c'
    ) | ForEach-Object { '"' + (Join-Path $srcDir $_) + '"' }

    $clArgs = @(
        '/nologo', '/O2', '/MT', '/LD', '/std:c17', '/W3', '/DNDEBUG',
        '/DRNNOISE_BUILD', '/DDLL_EXPORT',
        '/DOPUS_X86_MAY_HAVE_SSE', '/DOPUS_X86_MAY_HAVE_SSE2',
        ('/I"' + (Join-Path $srcDir 'include') + '"'),
        ('/I"' + (Join-Path $srcDir 'src') + '"'),
        ('/Fo"' + $objDir + '\\"'),
        ('/Fe"' + $dllPath + '"')
    ) + $sources

    # Run cl + dumpbin from a generated .bat so VsDevCmd environment setup
    # and argument quoting behave exactly as in a developer prompt.
    $batPath = Join-Path $workDir 'build-rnnoise.cmd'
    @(
        '@echo off'
        ('call "' + $vsDevCmd + '" -arch=x64 -host_arch=x64 >nul')
        'if errorlevel 1 exit /b %ERRORLEVEL%'
        ('cl ' + ($clArgs -join ' '))
        'if errorlevel 1 exit /b %ERRORLEVEL%'
        ('dumpbin /nologo /exports "' + $dllPath + '"')
    ) | Set-Content -LiteralPath $batPath -Encoding ascii
    $buildOutput = & cmd.exe /c $batPath
    $buildOutput | Write-Host
    if ($LASTEXITCODE -ne 0) { throw "cl/dumpbin failed to build rnnoise.dll (exit $LASTEXITCODE)." }
    if (-not (Test-Path -LiteralPath $dllPath)) { throw 'cl reported success but rnnoise.dll is missing.' }

    # Verify the exports the app P/Invokes actually exist in the DLL.
    $exportsText = $buildOutput -join "`n"
    foreach ($symbol in @('rnnoise_create', 'rnnoise_destroy', 'rnnoise_process_frame', 'rnnoise_get_frame_size')) {
        if ($exportsText -notmatch [regex]::Escape($symbol)) { throw "rnnoise.dll is missing export $symbol." }
    }

    Copy-Item -LiteralPath (Join-Path $srcDir 'COPYING') -Destination (Join-Path $outputDir 'RNNOISE-COPYING.txt') -Force
    Write-Host "rnnoise.dll built from xiph/rnnoise $rnnoiseRef ($rnnoiseCommit), model $modelVersion -> $dllPath"
}
catch {
    # Never leave a partial/unverified DLL behind (CI caches this folder).
    if (Test-Path -LiteralPath $outputDir) { Remove-Item -LiteralPath $outputDir -Recurse -Force -ErrorAction SilentlyContinue }
    Write-Host "::warning title=RNNoise build failed::AI noise reduction DLL was not built ($($_.Exception.Message)). The app will ship without it and use its silent safety fallback."
    throw
}
finally {
    if (Test-Path -LiteralPath $workDir) { Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue }
}
