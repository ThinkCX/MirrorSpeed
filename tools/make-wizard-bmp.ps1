# Generates installer\wizard-sidebar.bmp (164x314, the Modern UI welcome/finish sidebar art)
# in the light neumorphic style: soft gray panel, raised icon tile, ink wordmark,
# pure blue accent bar.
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

function C([int]$a, [int]$r, [int]$gg, [int]$b) {
    return [System.Drawing.Color]::FromArgb($a, $r, $gg, $b)
}

# background: soft vertical gray
$bgRect = New-Object System.Drawing.Rectangle(0, 0, $W, $H)
$bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush($bgRect, (C 255 0xEC 0xEE 0xF1), (C 255 0xDF 0xE2 0xE8), 90.0)
$g.FillRectangle($bg, $bgRect)
$bg.Dispose()

# subtle white glow top-left, soft shade bottom-right
$glow = New-Object System.Drawing.Drawing2D.GraphicsPath
$glow.AddEllipse(-70, -80, 260, 230)
$pgb = New-Object System.Drawing.Drawing2D.PathGradientBrush($glow)
$pgb.CenterPoint = New-Object System.Drawing.PointF(30, 10)
$pgb.CenterColor = (C 150 255 255 255)
$pgb.SurroundColors = @((C 0 255 255 255))
$g.FillPath($pgb, $glow)
$pgb.Dispose(); $glow.Dispose()

$shade = New-Object System.Drawing.Drawing2D.GraphicsPath
$shade.AddEllipse(40, 170, 230, 230)
$pgb2 = New-Object System.Drawing.Drawing2D.PathGradientBrush($shade)
$pgb2.CenterPoint = New-Object System.Drawing.PointF(150, 290)
$pgb2.CenterColor = (C 60 0x7C 0x86 0x98)
$pgb2.SurroundColors = @((C 0 0x7C 0x86 0x98))
$g.FillPath($pgb2, $shade)
$pgb2.Dispose(); $shade.Dispose()

# soft shadow under the raised icon tile
$tx = 50; $ty = 46; $ts = 64
$shadow = New-Object System.Drawing.Drawing2D.GraphicsPath
$shadow.AddEllipse(($tx - 2), ($ty + 18), ($ts + 14), ($ts + 14))
$spb = New-Object System.Drawing.Drawing2D.PathGradientBrush($shadow)
$spb.CenterPoint = New-Object System.Drawing.PointF(($tx + $ts / 2 + 6), ($ty + $ts / 2 + 8))
$spb.CenterColor = (C 95 0x6C 0x76 0x88)
$spb.SurroundColors = @((C 0 0x6C 0x76 0x88))
$g.FillPath($spb, $shadow)
$spb.Dispose(); $shadow.Dispose()

# crawler icon tile
$icon = [System.Drawing.Image]::FromFile($iconPath)
$g.DrawImage($icon, (New-Object System.Drawing.Rectangle($tx, $ty, $ts, $ts)))
$icon.Dispose()

# wordmark + tagline
$center = New-Object System.Drawing.StringFormat
$center.Alignment = [System.Drawing.StringAlignment]::Center
$center.LineAlignment = [System.Drawing.StringAlignment]::Near
$ink = New-Object System.Drawing.SolidBrush((C 255 0x17 0x19 0x1C))
$fTitle = New-Object System.Drawing.Font("Segoe UI", [single]17, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString("MirrorSpeed", $fTitle, $ink, (New-Object System.Drawing.PointF(($W / 2), 128)), $center)
$fTitle.Dispose()

$muted = New-Object System.Drawing.SolidBrush((C 255 0x6C 0x73 0x7E))
$fTag = New-Object System.Drawing.Font("Microsoft YaHei UI", [single]8.5, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString("GitHub 链接加速下载", $fTag, $muted, (New-Object System.Drawing.PointF(($W / 2), 152)), $center)
$fTag.Dispose()

# pure blue accent bar
$blue = New-Object System.Drawing.SolidBrush((C 255 0x2F 0x6B 0xFF))
$barW = 34; $barH = 3
$barPath = New-Object System.Drawing.Drawing2D.GraphicsPath
$barR = 1.5
$bx = ($W - $barW) / 2; $by = 174
$barPath.AddArc($bx, $by, ($barH), ($barH), 180, 90)
$barPath.AddArc(($bx + $barW - $barH), $by, $barH, $barH, 270, 90)
$barPath.AddArc(($bx + $barW - $barH), ($by + $barH - $barH), $barH, $barH, 0, 90)
$barPath.AddArc($bx, ($by + $barH - $barH), $barH, $barH, 90, 90)
$barPath.CloseFigure()
$g.FillPath($blue, $barPath)
$barPath.Dispose(); $blue.Dispose()

# feature hints
$dim = New-Object System.Drawing.SolidBrush((C 255 0x7B 0x82 0x8D))
$fSmall = New-Object System.Drawing.Font("Microsoft YaHei UI", [single]8, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString("真实吞吐测速", $fSmall, $dim, (New-Object System.Drawing.PointF(($W / 2), 196)), $center)
$g.DrawString("8 段并发下载", $fSmall, $dim, (New-Object System.Drawing.PointF(($W / 2), 213)), $center)
$g.DrawString("SHA-256 校验", $fSmall, $dim, (New-Object System.Drawing.PointF(($W / 2), 230)), $center)
$fSmall.Dispose()

# version
$fVer = New-Object System.Drawing.Font("Segoe UI", [single]7.5, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString("v1.2.1", $fVer, $dim, (New-Object System.Drawing.PointF(($W / 2), 284)), $center)
$fVer.Dispose()

$center.Dispose(); $ink.Dispose(); $muted.Dispose(); $dim.Dispose()
$g.Dispose()
$bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Bmp)
$bmp.Dispose()
"wizard bitmap written: $outPath"
