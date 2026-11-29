<#
.SYNOPSIS
    Renders the WorkTrace logo set for the MSIX package and the exe icon from one drawing.

.DESCRIPTION
    The mark: a rounded square in the dashboard accent (#2b7de9) with three white, staggered "lanes" standing for
    parallel work threads. It is drawn on a 16-unit grid, so the 16, 32, 48 and 256 px renderings land on whole
    pixels; small sizes are drawn without anti-aliased caps to stay sharp.

    Output (overwritten on every run):
      packaging/msix/Assets/*.png   logos referenced by packaging/msix/AppxManifest.xml
      src/WorkTrace.App/app.ico     multi-size exe icon (ApplicationIcon in the App project)

    To replace the drawing (for example with a designer's artwork) change Draw-Mark only, or put finished PNGs
    under the same names into packaging/msix/Assets and stop running this script.

    Runs on Windows PowerShell 5.1 or PowerShell 7 on Windows (System.Drawing).
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$repo = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $PSScriptRoot 'msix\Assets'
$icoPath = Join-Path $repo 'src\WorkTrace.App\app.ico'

$accent = [System.Drawing.Color]::FromArgb(255, 0x2b, 0x7d, 0xe9)
$white = [System.Drawing.Color]::White

# Lanes on the 16-unit grid: x from, x to, y top. Every lane is 2 units tall.
$lanes = @(
    @(3, 11, 4),
    @(5, 13, 7),
    @(3, 9, 10)
)

function New-RoundedPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    if ($r -le 0) {
        $path.AddRectangle((New-Object System.Drawing.RectangleF($x, $y, $w, $h)))
        return $path
    }
    $d = 2 * $r
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

# Draws the mark into the square ($left, $top, $size) of $g.
function Draw-Mark([System.Drawing.Graphics]$g, [single]$left, [single]$top, [single]$size) {
    $u = $size / 16.0
    $small = $size -le 32

    # Pixel-snapped edge of a grid coordinate.
    $snap = { param([single]$origin, [single]$units) [single][Math]::Floor($origin + $units * $u + 0.5) }

    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

    $x0 = & $snap $left 1; $y0 = & $snap $top 1
    $x1 = & $snap $left 15; $y1 = & $snap $top 15
    $radius = [Math]::Max(1.0, 3 * $u)
    $plate = New-RoundedPath $x0 $y0 ($x1 - $x0) ($y1 - $y0) $radius
    $brush = New-Object System.Drawing.SolidBrush($accent)
    $g.FillPath($brush, $plate)
    $brush.Dispose(); $plate.Dispose()

    $brush = New-Object System.Drawing.SolidBrush($white)
    if ($small) { $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::None }
    foreach ($lane in $lanes) {
        $lx0 = & $snap $left $lane[0]; $lx1 = & $snap $left $lane[1]
        $ly0 = & $snap $top $lane[2]; $ly1 = & $snap $top ($lane[2] + 2)
        $cap = if ($small) { 0 } else { ($ly1 - $ly0) / 2.0 }
        $bar = New-RoundedPath $lx0 $ly0 ($lx1 - $lx0) ($ly1 - $ly0) $cap
        $g.FillPath($brush, $bar)
        $bar.Dispose()
    }
    $brush.Dispose()
}

# A transparent $w x $h image with the mark centred, the mark taking $fraction of the shorter side.
function New-Image([int]$w, [int]$h, [double]$fraction) {
    $bitmap = New-Object System.Drawing.Bitmap($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.Clear([System.Drawing.Color]::Transparent)
    $size = [Math]::Round([Math]::Min($w, $h) * $fraction)
    Draw-Mark $g ([Math]::Floor(($w - $size) / 2)) ([Math]::Floor(($h - $size) / 2)) $size
    $g.Dispose()
    return $bitmap
}

function Save-Png([int]$w, [int]$h, [double]$fraction, [string]$name) {
    $bitmap = New-Image $w $h $fraction
    $bitmap.Save((Join-Path $assets $name), [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
}

New-Item -ItemType Directory -Force $assets | Out-Null
Get-ChildItem $assets -Filter '*.png' | Remove-Item -Force

$scales = @{ 100 = 1.0; 125 = 1.25; 150 = 1.5; 200 = 2.0; 400 = 4.0 }

foreach ($scale in $scales.Keys) {
    $f = $scales[$scale]
    $px = { param([int]$n) [int][Math]::Round($n * $f) }
    Save-Png (& $px 50) (& $px 50) 1.0 "StoreLogo.scale-$scale.png"
    Save-Png (& $px 44) (& $px 44) 1.0 "Square44x44Logo.scale-$scale.png"
    Save-Png (& $px 71) (& $px 71) 0.66 "SmallTile.scale-$scale.png"
    Save-Png (& $px 150) (& $px 150) 0.5 "Square150x150Logo.scale-$scale.png"
    Save-Png (& $px 310) (& $px 150) 0.5 "Wide310x150Logo.scale-$scale.png"
    Save-Png (& $px 310) (& $px 310) 0.5 "LargeTile.scale-$scale.png"
}

# Taskbar, Start list, Explorer: the plate is the mark, so plated and unplated variants are the same picture.
foreach ($size in 16, 24, 32, 48, 256) {
    Save-Png $size $size 1.0 "Square44x44Logo.targetsize-$size.png"
    Save-Png $size $size 1.0 "Square44x44Logo.targetsize-${size}_altform-unplated.png"
}

# Exe icon: every size as a PNG entry (supported since Windows Vista).
$icoSizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = foreach ($size in $icoSizes) {
    $bitmap = New-Image $size $size 1.0
    $stream = New-Object System.IO.MemoryStream
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    , $stream.ToArray()
}

$out = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter($out)
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$icoSizes.Count)
$offset = 6 + 16 * $icoSizes.Count
for ($i = 0; $i -lt $icoSizes.Count; $i++) {
    $dim = if ($icoSizes[$i] -ge 256) { 0 } else { $icoSizes[$i] }
    $writer.Write([byte]$dim); $writer.Write([byte]$dim); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image) }
$writer.Flush()
[System.IO.File]::WriteAllBytes($icoPath, $out.ToArray())
$writer.Dispose()

$count = (Get-ChildItem $assets -Filter '*.png').Count
Write-Host "Assets: $count PNG files, app.ico with $($icoSizes.Count) sizes."
