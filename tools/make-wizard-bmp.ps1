# Generates installer\wizard-sidebar.bmp (164x314, Modern UI welcome/finish sidebar)
# for the "Mirror Dispatch Table" identity: warm paper, graphite instrument foot,
# mirrored-route app icon, and three route-coloured feature marks.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\make-wizard-bmp.ps1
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

function Color([int]$r, [int]$gg, [int]$b, [int]$a = 255) {
    return [System.Drawing.Color]::FromArgb($a, $r, $gg, $b)
}

function New-RoundedPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc(($x + $w - $d), $y, $d, $d, 270, 90)
    $p.AddArc(($x + $w - $d), ($y + $h - $d), $d, $d, 0, 90)
    $p.AddArc($x, ($y + $h - $d), $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# Warm drafting paper field.
$paper = New-Object System.Drawing.SolidBrush((Color 0xEC 0xE8 0xDD))
$g.FillRectangle($paper, 0, 0, $W, $H)
$paper.Dispose()

# Sparse drafting ticks along the edges.
$tickPen = New-Object System.Drawing.Pen((Color 0xC8 0xC1 0xB2), 1)
foreach ($y in @(34, 76, 118, 160, 202, 244)) {
    $g.DrawLine($tickPen, 12, $y, 18, $y)
    $g.DrawLine($tickPen, ($W - 18), $y, ($W - 12), $y)
}
$tickPen.Dispose()

# New graphite route icon.
$icon = [System.Drawing.Image]::FromFile($iconPath)
$g.DrawImage($icon, (New-Object System.Drawing.Rectangle(46, 34, 72, 72)))
$icon.Dispose()

$center = New-Object System.Drawing.StringFormat
$center.Alignment = [System.Drawing.StringAlignment]::Center
$center.LineAlignment = [System.Drawing.StringAlignment]::Near

$ink = New-Object System.Drawing.SolidBrush((Color 0x17 0x20 0x25))
$fTitle = New-Object System.Drawing.Font("Bahnschrift", [single]20, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString("MirrorSpeed", $fTitle, $ink, (New-Object System.Drawing.PointF(($W / 2), 119)), $center)
$fTitle.Dispose()

$muted = New-Object System.Drawing.SolidBrush((Color 0x3F 0x4D 0x51))
$fTag = New-Object System.Drawing.Font("Microsoft YaHei UI", [single]9, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString("镜像调度台  ·  下载与访问", $fTag, $muted, (New-Object System.Drawing.PointF(($W / 2), 148)), $center)
$fTag.Dispose()

# Signal-lacquer rule.
$signal = New-Object System.Drawing.SolidBrush((Color 0xC4 0x42 0x32))
$rule = New-RoundedPath 64 171 36 4 2
$g.FillPath($signal, $rule)
$rule.Dispose(); $signal.Dispose()

# Feature record rows, each with a route identity mark.
$rows = @(
    @{ Y = 191; Color = (Color 0x35 0x58 0xC4); Text = "真实吞吐测速" },
    @{ Y = 209; Color = (Color 0x00 0x6E 0x75); Text = "8 段并发下载" },
    @{ Y = 227; Color = (Color 0x87 0x5B 0x0E); Text = "SHA-256 校验" }
)
$fSmall = New-Object System.Drawing.Font("Microsoft YaHei UI", [single]8.5, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$rowInk = New-Object System.Drawing.SolidBrush((Color 0x3F 0x4D 0x51))
foreach ($row in $rows) {
    $mark = New-Object System.Drawing.SolidBrush([System.Drawing.Color]$row.Color)
    $g.FillRectangle($mark, 39, ($row.Y + 4), 5, 5)
    $mark.Dispose()
    $g.DrawString($row.Text, $fSmall, $rowInk, (New-Object System.Drawing.PointF(($W / 2), $row.Y)), $center.Clone())
}
$fSmall.Dispose(); $rowInk.Dispose()

# Graphite instrument foot.
$footer = New-Object System.Drawing.Drawing2D.GraphicsPath
$footer.AddArc(0, 252, 36, 36, 180, 90)
$footer.AddLine(18, 252, ($W - 18), 252)
$footer.AddArc(($W - 36), 252, 36, 36, 270, 90)
$footer.AddLine($W, 288, $W, $H)
$footer.AddLine($W, $H, 0, $H)
$footer.CloseFigure()
$graphite = New-Object System.Drawing.SolidBrush((Color 0x17 0x1C 0x20))
$g.FillPath($graphite, $footer)
$graphite.Dispose(); $footer.Dispose()

$railLine = New-Object System.Drawing.Pen((Color 0x36 0x42 0x48), 1)
$g.DrawLine($railLine, 28, 263, ($W - 28), 263)
$railLine.Dispose()

$rail = New-Object System.Drawing.SolidBrush((Color 0xA3 0xAF 0xAF))
$paperText = New-Object System.Drawing.SolidBrush((Color 0xF3 0xEF 0xE5))
$fRail = New-Object System.Drawing.Font("Microsoft YaHei UI", [single]8.5, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString("MIRROR DISPATCH", $fRail, $rail, (New-Object System.Drawing.PointF(($W / 2), 270)), $center)
$g.DrawString("v1.3.3", $fRail, $paperText, (New-Object System.Drawing.PointF(($W / 2), 286)), $center)
$fRail.Dispose(); $rail.Dispose(); $paperText.Dispose()

$center.Dispose(); $ink.Dispose(); $muted.Dispose()
$g.Dispose()
$bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Bmp)
$bmp.Dispose()
"wizard bitmap written: $outPath"
