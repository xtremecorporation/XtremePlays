# Generates the Inno Setup wizard BMP images from the brand logo at
# build time, so no binary images need to be committed to the repo.
# Large images: dark violet gradient with the logo centered.
# Small images: white background with the logo centered.
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$logoPath = Join-Path $repoRoot 'src\XtremePlays.App\Assets\BrandLogo.png'
$outDir = Join-Path $PSScriptRoot 'inno'
if (-not (Test-Path -LiteralPath $logoPath)) { throw "Brand logo is missing: $logoPath" }
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

Add-Type -AssemblyName System.Drawing
$logo = [System.Drawing.Image]::FromFile($logoPath)
try {
    function New-WizardImage {
        param([string]$Name, [int]$Width, [int]$Height, [bool]$Dark)
        $bmp = New-Object System.Drawing.Bitmap($Width, $Height)
        $gfx = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $gfx.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
            $gfx.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            if ($Dark) {
                $top = [System.Drawing.Color]::FromArgb(20, 20, 39)
                $bottom = [System.Drawing.Color]::FromArgb(58, 30, 92)
                $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
                    (New-Object System.Drawing.Rectangle(0, 0, $Width, $Height)), $top, $bottom, 90.0)
                $gfx.FillRectangle($brush, 0, 0, $Width, $Height)
                $brush.Dispose()
                $logoSize = [int]($Width * 0.62)
            } else {
                $gfx.Clear([System.Drawing.Color]::White)
                $logoSize = [int]($Width * 0.86)
            }
            $x = [int](($Width - $logoSize) / 2)
            $y = [int](($Height - $logoSize) / 2)
            if ($Dark) {
                # White rounded tile behind the logo, like the app icon.
                $tile = New-Object System.Drawing.Rectangle($x, $y, $logoSize, $logoSize)
                $radius = [int]($logoSize * 0.18)
                $path = New-Object System.Drawing.Drawing2D.GraphicsPath
                $path.AddArc($tile.X, $tile.Y, $radius, $radius, 180, 90)
                $path.AddArc($tile.Right - $radius, $tile.Y, $radius, $radius, 270, 90)
                $path.AddArc($tile.Right - $radius, $tile.Bottom - $radius, $radius, $radius, 0, 90)
                $path.AddArc($tile.X, $tile.Bottom - $radius, $radius, $radius, 90, 90)
                $path.CloseFigure()
                $gfx.FillPath([System.Drawing.Brushes]::White, $path)
                $path.Dispose()
                $inset = [int]($logoSize * 0.06)
                $gfx.DrawImage($logo, $x + $inset, $y + $inset, $logoSize - 2 * $inset, $logoSize - 2 * $inset)
            } else {
                $gfx.DrawImage($logo, $x, $y, $logoSize, $logoSize)
            }
            $bmp.Save((Join-Path $outDir $Name), [System.Drawing.Imaging.ImageFormat]::Bmp)
        } finally {
            $gfx.Dispose()
            $bmp.Dispose()
        }
    }

    New-WizardImage 'wizard-164x314.bmp' 164 314 $true
    New-WizardImage 'wizard-246x471.bmp' 246 471 $true
    New-WizardImage 'wizard-328x628.bmp' 328 628 $true
    New-WizardImage 'wizard-small-55.bmp' 55 55 $false
    New-WizardImage 'wizard-small-83.bmp' 83 83 $false
    New-WizardImage 'wizard-small-110.bmp' 110 110 $false
    Write-Host 'Wizard images generated.'
} finally {
    $logo.Dispose()
}
