# Generates Assets/icon-master.png (1024x1024) for the "Mirror Dispatch Table" identity.
# Two mirrored paper routes converge on a signal-lacquer magnetic pole inside a graphite tile.
# Run tools\make-icon.ps1 afterwards to rebuild icon256.png and app.ico from this master.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$outPath = Join-Path $root 'Assets\icon-master.png'

$S = 1024
$bmp = New-Object System.Drawing.Bitmap($S, $S, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
$g.Clear([System.Drawing.Color]::Transparent)

function New-RoundedPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    if ($d -gt $w) { $d = $w }
    if ($d -gt $h) { $d = $h }
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc(($x + $w - $d), $y, $d, $d, 270, 90)
    $p.AddArc(($x + $w - $d), ($y + $h - $d), $d, $d, 0, 90)
    $p.AddArc($x, ($y + $h - $d), $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function Color([int]$r, [int]$gg, [int]$b, [int]$a = 255) {
    return [System.Drawing.Color]::FromArgb($a, $r, $gg, $b)
}

# Graphite instrument tile.
$tile = New-RoundedPath 0 0 $S $S 224
$tileBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
    (New-Object System.Drawing.Rectangle(0, 0, $S, $S)),
    (Color 0x25 0x2D 0x32),
    (Color 0x12 0x17 0x1A),
    90.0)
$g.FillPath($tileBrush, $tile)
$tileBrush.Dispose()

# Machined hairline around the edge.
$edge = New-RoundedPath 14 14 ($S - 28) ($S - 28) 212
$edgePen = New-Object System.Drawing.Pen((Color 0x36 0x42 0x48), 14)
$g.DrawPath($edgePen, $edge)
$edgePen.Dispose(); $edge.Dispose()

# Mirrored routes in warm paper white.
$paper = Color 0xF3 0xEF 0xE5
$routePen = New-Object System.Drawing.Pen($paper, 68)
$routePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$routePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$routePen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

$upper = @(
    (New-Object System.Drawing.PointF(178, 296)),
    (New-Object System.Drawing.PointF(350, 296)),
    (New-Object System.Drawing.PointF(512, 458)),
    (New-Object System.Drawing.PointF(674, 296)),
    (New-Object System.Drawing.PointF(846, 296))
)
$lower = @(
    (New-Object System.Drawing.PointF(178, 728)),
    (New-Object System.Drawing.PointF(350, 728)),
    (New-Object System.Drawing.PointF(512, 566)),
    (New-Object System.Drawing.PointF(674, 728)),
    (New-Object System.Drawing.PointF(846, 728))
)
$g.DrawLines($routePen, [System.Drawing.PointF[]]$upper)
$g.DrawLines($routePen, [System.Drawing.PointF[]]$lower)
$routePen.Dispose()

# Dark seat separates the active pole from passing routes.
$halo = New-Object System.Drawing.SolidBrush((Color 0x17 0x1C 0x20))
$g.FillEllipse($halo, 430, 430, 164, 164)
$halo.Dispose()

# Signal lacquer magnetic pole.
$signal = New-Object System.Drawing.SolidBrush((Color 0xFF 0x73 0x5B))
$g.FillEllipse($signal, 454, 454, 116, 116)
$signal.Dispose()

# Small mercury highlight gives the pole a reflective, tangible centre.
$spark = New-Object System.Drawing.SolidBrush((Color 0xFF 0xE6 0xDE 210))
$g.FillEllipse($spark, 476, 473, 30, 30)
$spark.Dispose()

$g.Dispose(); $tile.Dispose()
$bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()

"icon master written: $outPath"
