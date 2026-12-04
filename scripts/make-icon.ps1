# Generates src/MusicBurner.App/Assets/MusicBurner.ico: a red compact disc on a dark
# rounded square (hi-fi retro palette). Each size is drawn natively (no downscaling) and
# stored as a PNG frame inside the ICO container (supported since Windows Vista).
# Windows only (System.Drawing). Run: pwsh scripts/make-icon.ps1
#Requires -Version 7
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$repo = Split-Path -Parent $PSScriptRoot
$target = Join-Path $repo 'src/MusicBurner.App/Assets/MusicBurner.ico'
$sizes = 16, 24, 32, 48, 64, 128, 256

function New-Frame([int] $size) {
    $bmp = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = [double] $size

    # Dark panel with rounded corners.
    $r = $s * 0.18
    $panel = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $panel.AddArc(0, 0, 2 * $r, 2 * $r, 180, 90)
    $panel.AddArc($s - 2 * $r - 1, 0, 2 * $r, 2 * $r, 270, 90)
    $panel.AddArc($s - 2 * $r - 1, $s - 2 * $r - 1, 2 * $r, 2 * $r, 0, 90)
    $panel.AddArc(0, $s - 2 * $r - 1, 2 * $r, 2 * $r, 90, 90)
    $panel.CloseFigure()
    $g.FillPath([System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 24, 24, 28)), $panel)

    $c = $s / 2
    function Circle($brush, [double] $radius) {
        $g.FillEllipse($brush, [single]($c - $radius), [single]($c - $radius), [single](2 * $radius), [single](2 * $radius))
    }

    # Disc body, grooves, label ring and spindle hole.
    $red = [System.Drawing.Color]::FromArgb(255, 226, 38, 43)
    Circle ([System.Drawing.SolidBrush]::new($red)) ($s * 0.42)
    if ($size -ge 32) {
        $groove = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(110, 120, 10, 14), [single][Math]::Max(1.0, $s / 128))
        foreach ($k in 0.36, 0.30, 0.24) {
            $rad = $s * $k
            $g.DrawEllipse($groove, [single]($c - $rad), [single]($c - $rad), [single](2 * $rad), [single](2 * $rad))
        }
        # Specular highlight across the upper-left quadrant.
        $shine = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(150, 255, 190, 190), [single][Math]::Max(1.0, $s / 40))
        $rad = $s * 0.33
        $g.DrawArc($shine, [single]($c - $rad), [single]($c - $rad), [single](2 * $rad), [single](2 * $rad), 200, 50)
    }
    Circle ([System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 150, 20, 26))) ($s * 0.15)
    Circle ([System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 24, 24, 28))) ($s * 0.07)

    $g.Dispose()
    $ms = [System.IO.MemoryStream]::new()
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $ms.ToArray()
}

$frames = foreach ($size in $sizes) { , (New-Frame $size) }

$out = [System.IO.MemoryStream]::new()
$w = [System.IO.BinaryWriter]::new($out)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)  # ICONDIR
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {                                      # ICONDIRENTRY
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$frames[$i].Length); $w.Write([uint32]$offset)
    $offset += $frames[$i].Length
}
foreach ($f in $frames) { $w.Write($f) }
$w.Flush()
[System.IO.File]::WriteAllBytes($target, $out.ToArray())
Write-Host "Wrote $target ($($out.Length) bytes, sizes $($sizes -join ', '))"
