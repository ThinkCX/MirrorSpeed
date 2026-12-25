# Generates Assets/icon-master.png (1024x1024): neumorphic light-gray tile with a
# geometric crawler emblem (ink legs + head, pure blue body) matching the app's
# grayscale + pure-accent UI style. Run tools\make-icon.ps1 afterwards to rebuild
# icon256.png and app.ico from the master.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$outPath = Join-Path $root 'Assets\icon-master.png'

$S = 1024
$bmp = New-Object System.Drawing.Bitmap($S, $S, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
$g.Clear([System.Drawing.Color]::FromArgb(255, 0xE9, 0xEB, 0xEF))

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

function C([int]$a, [int]$r, [int]$gg, [int]$b) {
    return [System.Drawing.Color]::FromArgb($a, $r, $gg, $b)
}

$tile = New-RoundedPath 0 0 $S $S 230

# --- tile base: soft light gradient (top-left lighter, bottom-right slightly darker) ---
$rect = New-Object System.Drawing.Rectangle(0, 0, $S, $S)
$bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, (C 255 0xF5 0xF6 0xF8), (C 255 0xDF 0xE3 0xEA), 45.0)
$g.FillPath($bg, $tile)
$bg.Dispose()

# --- inner neumorphic light: white glow from the top-left, soft shade toward bottom-right ---
$g.SetClip($tile)
$hlRect = New-Object System.Drawing.Rectangle(0, 0, $S, $S)
$hl = New-Object System.Drawing.Drawing2D.LinearGradientBrush($hlRect, (C 150 255 255 255), (C 0 255 255 255), 45.0)
$hlBlend = New-Object System.Drawing.Drawing2D.ColorBlend(3)
$hlBlend.Colors = @((C 175 255 255 255), (C 0 255 255 255), (C 0 255 255 255))
$hlBlend.Positions = @([single]0.0, [single]0.5, [single]1.0)
$hl.InterpolationColors = $hlBlend
$g.FillRectangle($hl, $hlRect)
$hl.Dispose()

$sh = New-Object System.Drawing.Drawing2D.LinearGradientBrush($hlRect, (C 0 0x8F 0x99 0xAA), (C 70 0x8F 0x99 0xAA), 45.0)
$shBlend = New-Object System.Drawing.Drawing2D.ColorBlend(3)
$shBlend.Colors = @((C 0 0x8F 0x99 0xAA), (C 0 0x8F 0x99 0xAA), (C 80 0x8F 0x99 0xAA))
$shBlend.Positions = @([single]0.0, [single]0.45, [single]1.0)
$sh.InterpolationColors = $shBlend
$g.FillRectangle($sh, $hlRect)
$sh.Dispose()
$g.ResetClip()

# --- inner bevel ring (white top-left -> gray bottom-right) ---
$bevel = New-RoundedPath 14 14 ($S - 28) ($S - 28) 216
$bevelBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, (C 235 255 255 255), (C 190 0xB4 0xBC 0xCA), 45.0)
$bevelPen = New-Object System.Drawing.Pen($bevelBrush, 12)
$g.DrawPath($bevelPen, $bevel)
$bevelPen.Dispose(); $bevelBrush.Dispose(); $bevel.Dispose()

# --- outer edge hairline for definition on light backgrounds ---
$edgeColor = C 120 0xB6 0xBD 0xC9
$edgePen = New-Object System.Drawing.Pen($edgeColor, [single]7)
$g.DrawPath($edgePen, $tile)
$edgePen.Dispose()

# ===================== geometric crawler =====================
$ink = C 255 0x17 0x19 0x1C
$blue = C 255 0x2F 0x6B 0xFF

function Draw-Leg([single]$x1, [single]$y1, [single]$x2, [single]$y2, [single]$x3, [single]$y3) {
    $pen = New-Object System.Drawing.Pen($ink, 46)
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $pts = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF($x1, $y1)),
        (New-Object System.Drawing.PointF($x2, $y2)),
        (New-Object System.Drawing.PointF($x3, $y3))
    )
    $g.DrawLines($pen, $pts)
    $pen.Dispose()
}

# right side legs (4), then mirrored to the left
$legs = @(
    @(548, 400, 668, 400, 728, 324),
    @(610, 460, 734, 460, 808, 386),
    @(610, 620, 734, 620, 808, 694),
    @(548, 680, 668, 680, 728, 756)
)
foreach ($l in $legs) {
    Draw-Leg $l[0] $l[1] $l[2] $l[3] $l[4] $l[5]
    Draw-Leg ($S - $l[0]) $l[1] ($S - $l[2]) $l[3] ($S - $l[4]) $l[5]
}

function Draw-Diamond([single]$cx, [single]$cy, [single]$side, [single]$radius, [System.Drawing.Brush]$brush) {
    $p = New-RoundedPath ($cx - $side / 2) ($cy - $side / 2) $side $side $radius
    $m = New-Object System.Drawing.Drawing2D.Matrix
    $m.RotateAt(45, (New-Object System.Drawing.PointF($cx, $cy)))
    $p.Transform($m)
    $g.FillPath($brush, $p)
    $m.Dispose(); $p.Dispose()
}

# body: pure blue rounded diamond
$blueBrush = New-Object System.Drawing.SolidBrush($blue)
Draw-Diamond 512 540 272 40 $blueBrush

# white diagonal slash inside the body
$slashPen = New-Object System.Drawing.Pen((C 255 255 255 255), 18)
$slashPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$slashPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$g.DrawLine($slashPen, 456, 596, 568, 484)
$slashPen.Dispose()

# head: ink rounded diamond
$inkBrush = New-Object System.Drawing.SolidBrush($ink)
Draw-Diamond 512 274 82 22 $inkBrush

$blueBrush.Dispose(); $inkBrush.Dispose()
$g.Dispose()

$bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
"icon master written: $outPath"
