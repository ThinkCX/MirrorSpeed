# Regenerates Assets/icon256.png and Assets/app.ico from Assets/icon-master.png
# (1024x1024 source: geometric crawler emblem on a navy tile).
# app.ico uses the classic hybrid layout: 32bpp DIB frames for 16-128 px and a
# PNG frame for 256 px, so Explorer, WPF, and NSIS all pick up the right icon.
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\make-icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$outDir = Join-Path $PSScriptRoot '..\Assets'
$outDir = (Resolve-Path $outDir).Path
$masterPath = Join-Path $outDir 'icon-master.png'
$master = [System.Drawing.Image]::FromFile($masterPath)

function New-RoundedPath([double]$x, [double]$y, [double]$w, [double]$h, [double]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc([single]$x, [single]$y, [single]$d, [single]$d, 180, 90)
    $p.AddArc([single]($x + $w - $d), [single]$y, [single]$d, [single]$d, 270, 90)
    $p.AddArc([single]($x + $w - $d), [single]($y + $h - $d), [single]$d, [single]$d, 0, 90)
    $p.AddArc([single]$x, [single]($y + $h - $d), [single]$d, [single]$d, 90, 90)
    $p.CloseFigure()
    return $p
}

function Render-Icon([int]$size, [double]$cornerRatio = 0.225) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $radius = [single]($size * $cornerRatio)
    $path = New-RoundedPath 0 0 $size $size $radius
    $g.SetClip($path)
    $g.DrawImage($master, (New-Object System.Drawing.Rectangle(0, 0, $size, $size)))
    $g.ResetClip()

    # subtle inner stroke so the tile keeps its edge on dark backgrounds
    if ($size -ge 24) {
        $inset = [single]([Math]::Max(0.5, $size * 0.007))
        $stroke = New-RoundedPath $inset $inset ($size - 2 * $inset) ($size - 2 * $inset) ([single]([Math]::Max(1, $radius - $inset)))
        $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(56, 255, 255, 255), [single]([Math]::Max(1, $size * 0.0065)))
        $g.DrawPath($pen, $stroke)
        $pen.Dispose(); $stroke.Dispose()
    }
    $path.Dispose()
    $g.Dispose()
    return $bmp
}

function Get-PngBytes([System.Drawing.Bitmap]$bmp) {
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()
    $ms.Dispose()
    return $bytes
}

# 32bpp BGRA DIB frame (BITMAPINFOHEADER + bottom-up XOR pixels + 1bpp AND mask)
function Get-DibBytes([System.Drawing.Bitmap]$bmp) {
    $s = $bmp.Width
    $rect = New-Object System.Drawing.Rectangle(0, 0, $s, $s)
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $data.Stride
    $raw = New-Object byte[] ($stride * $s)
    [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $raw, 0, $raw.Length)
    $bmp.UnlockBits($data)

    $maskRow = [int]([Math]::Floor(($s + 31) / 32) * 4)
    $xorSize = $s * $s * 4
    $andSize = $maskRow * $s

    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    # BITMAPINFOHEADER
    $bw.Write([uint32]40)
    $bw.Write([int32]$s)
    $bw.Write([int32]($s * 2))
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]0)
    $bw.Write([uint32]($xorSize + $andSize))
    $bw.Write([int32]0); $bw.Write([int32]0)
    $bw.Write([uint32]0); $bw.Write([uint32]0)

    # XOR bitmap, bottom-up
    for ($y = $s - 1; $y -ge 0; $y--) {
        $bw.Write($raw, ($y * $stride), ($s * 4))
    }
    # AND mask, bottom-up (1 = transparent)
    for ($y = $s - 1; $y -ge 0; $y--) {
        $row = New-Object byte[] $maskRow
        $base = $y * $stride
        for ($x = 0; $x -lt $s; $x++) {
            if ($raw[$base + $x * 4 + 3] -lt 128) {
                $row[$x -shr 3] = $row[$x -shr 3] -bor (0x80 -shr ($x -band 7))
            }
        }
        $bw.Write($row)
    }
    $bw.Flush()
    $bytes = $ms.ToArray()
    $bw.Dispose(); $ms.Dispose()
    return $bytes
}

# icon256.png (shown in the title bar and on the home screen)
$icon256 = Render-Icon 256
$icon256.Save((Join-Path $outDir 'icon256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$icon256.Dispose()

# app.ico: DIB frames for small sizes + PNG frame for 256
$sizes = @(256, 128, 64, 48, 32, 24, 16)
$frames = @()
foreach ($s in $sizes) {
    $b = Render-Icon $s
    if ($s -ge 256) { $frames += ,@($s, (Get-PngBytes $b)) }
    else { $frames += ,@($s, (Get-DibBytes $b)) }
    $b.Dispose()
}

$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($out)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($fr in $frames) {
    $s = [int]$fr[0]; $bytes = [byte[]]$fr[1]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim)
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$bytes.Length); $bw.Write([uint32]$offset)
    $offset += $bytes.Length
}
foreach ($fr in $frames) { $bw.Write([byte[]]$fr[1]) }
$bw.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $outDir 'app.ico'), $out.ToArray())
$bw.Dispose(); $out.Dispose()
$master.Dispose()

"icon written: $(Join-Path $outDir 'app.ico') ($((Get-Item (Join-Path $outDir 'app.ico')).Length) bytes), frames: $($sizes -join ',')"
