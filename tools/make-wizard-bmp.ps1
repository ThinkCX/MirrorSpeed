# Generates installer\wizard-sidebar.bmp (164x314, the Modern UI welcome/finish sidebar art)
# with the MirrorSpeed navy theme, crawler icon tile, wordmark and version.
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\make-wizard-bmp.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$iconPath = Join-Path $root 'Assets\icon256.png'
$outPath = Join-Path $root 'installer\wizard-sidebar.bmp'

$W = 164; $H = 314
$bmp = New-Object System.Drawing.Bitmap($W, $H, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit

function New-Color([int]$a, [int]$r, [int]$gg, [int]$b) {
    return [System.Drawing.Color]::FromArgb($a, $r, $gg, $b)
}

# background gradient
$bgRect = New-Object System.Drawing.Rectangle(0, 0, $W, $H)
$bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush($bgRect, (New-Color 255 14 24 50), (New-Color 255 6 10 21), 65.0)
$g.FillRectangle($bg, $bgRect)
$bg.Dispose()

function Add-Glow([single]$cx, [single]$cy, [single]$rx, [single]$ry, [int]$r, [int]$gg, [int]$b, [int]$alpha) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddEllipse(($cx - $rx), ($cy - $ry), ($rx * 2), ($ry * 2))
    $pgb = New-Object System.Drawing.Drawing2D.PathGradientBrush($path)
    $pgb.CenterPoint = New-Object System.Drawing.PointF($cx, $cy)
    $pgb.CenterColor = (New-Color $alpha $r $gg $b)
    $pgb.SurroundColors = @((New-Color 0 $r $gg $b))
    $g.FillEllipse($pgb, ($cx - $rx), ($cy - $ry), ($rx * 2), ($ry * 2))
    $pgb.Dispose(); $path.Dispose()
}

Add-Glow 82 78 110 100 62 110 255 70
Add-Glow 20 250 120 90 31 160 200 34
Add-Glow 150 200 90 110 139 108 255 30

# crawler icon tile
$icon = [System.Drawing.Image]::FromFile($iconPath)
$size = 68
$ix = [int](($W - $size) / 2); $iy = 46
$g.DrawImage($icon, (New-Object System.Drawing.Rectangle($ix, $iy, $size, $size)))
$icon.Dispose()

# wordmark
$center = New-Object System.Drawing.StringFormat
$center.Alignment = [System.Drawing.StringAlignment]::Center
$center.LineAlignment = [System.Drawing.StringAlignment]::Near
$white = New-Object System.Drawing.SolidBrush((New-Color 255 242 245 255))
$fTitle = New-Object System.Drawing.Font("Segoe UI", [single]16.5, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString("MirrorSpeed", $fTitle, $white, (New-Object System.Drawing.PointF(($W / 2), 128)), $center)
$fTitle.Dispose()

$muted = New-Object System.Drawing.SolidBrush((New-Color 255 143 163 212))
$fTag = New-Object System.Drawing.Font("Microsoft YaHei UI", [single]8.5, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString("GitHub 链接加速下载", $fTag, $muted, (New-Object System.Drawing.PointF(($W / 2), 153)), $center)
$fTag.Dispose()

# thin accent divider
$lineY = 178
$lineRect = New-Object System.Drawing.Rectangle(32, $lineY, ($W - 64), 2)
$lineBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($lineRect, (New-Color 0 76 141 255), (New-Color 200 139 108 255), 0.0)
$blend = New-Object System.Drawing.Drawing2D.ColorBlend(3)
$blend.Colors = @((New-Color 0 76 141 255), (New-Color 210 124 156 255), (New-Color 0 139 108 255))
$blend.Positions = @([single]0.0, [single]0.5, [single]1.0)
$lineBrush.InterpolationColors = $blend
$g.FillRectangle($lineBrush, $lineRect)
$lineBrush.Dispose()

# short feature hints (tiny)
$dim = New-Object System.Drawing.SolidBrush((New-Color 255 116 130 164))
$fSmall = New-Object System.Drawing.Font("Microsoft YaHei UI", [single]8, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString("多镜像测速", $fSmall, $dim, (New-Object System.Drawing.PointF(($W / 2), 196)), $center)
$g.DrawString("断点续传", $fSmall, $dim, (New-Object System.Drawing.PointF(($W / 2), 213)), $center)
$g.DrawString("在线更新", $fSmall, $dim, (New-Object System.Drawing.PointF(($W / 2), 230)), $center)
$fSmall.Dispose()

# version
$fVer = New-Object System.Drawing.Font("Segoe UI", [single]7.5, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString("v1.0.0", $fVer, $dim, (New-Object System.Drawing.PointF(($W / 2), 286)), $center)
$fVer.Dispose()

$center.Dispose(); $white.Dispose(); $muted.Dispose(); $dim.Dispose()
$g.Dispose()
$bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Bmp)
$bmp.Dispose()
"wizard bitmap written: $outPath"
