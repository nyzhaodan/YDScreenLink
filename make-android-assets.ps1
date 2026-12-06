Add-Type -AssemblyName System.Drawing

$resRoot = Join-Path $PSScriptRoot 'android\app\src\main\res'

function New-Dir($p) { if (-not (Test-Path $p)) { New-Item -ItemType Directory -Path $p -Force | Out-Null } }

# 圆角矩形路径
function New-RoundRect($x, $y, $w, $h, $r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# ---------- 图标 ----------
function New-Icon($size, $path) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.InterpolationMode = 'HighQualityBicubic'

    $rect = New-Object System.Drawing.Rectangle(0, 0, $size, $size)
    # 底色：深蓝黑渐变
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect,
        [System.Drawing.Color]::FromArgb(255, 16, 24, 38),
        [System.Drawing.Color]::FromArgb(255, 8, 12, 20),
        45.0)
    $rr = New-RoundRect 0 0 $size $size ([int]($size * 0.22))
    $g.FillPath($bg, $rr)

    # 蓝色光晕
    $glow = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.Rectangle(0, 0, $size, $size)),
        [System.Drawing.Color]::FromArgb(60, 74, 140, 255),
        [System.Drawing.Color]::FromArgb(0, 74, 140, 255),
        90.0)
    $g.FillPath($glow, $rr)

    # 后面的小屏（右上）
    $sw = [int]($size * 0.34); $sh = [int]($size * 0.24)
    $sx = [int]($size * 0.50); $sy = [int]($size * 0.20)
    $p2 = New-RoundRect $sx $sy $sw $sh ([int]($size * 0.035))
    $pen2 = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 90, 150, 255)), ([float]($size * 0.045))
    $pen2.LineJoin = 'Round'
    $g.DrawPath($pen2, $p2)

    # 前面的大屏（左下）
    $bw = [int]($size * 0.46); $bh = [int]($size * 0.32)
    $bx = [int]($size * 0.16); $by = [int]($size * 0.40)
    $p1 = New-RoundRect $bx $by $bw $bh ([int]($size * 0.04))
    $pen1 = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([float]($size * 0.055))
    $pen1.LineJoin = 'Round'
    $g.DrawPath($pen1, $p1)

    # 屏幕底座
    $baseW = [int]($bw * 0.34)
    $baseX = $bx + [int](($bw - $baseW) / 2)
    $baseY = $by + $bh - [int]($size * 0.01)
    $penB = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([float]($size * 0.045))
    $penB.StartCap = 'Round'; $penB.EndCap = 'Round'
    $g.DrawLine($penB, $baseX, $baseY, ($baseX + $baseW), $baseY)

    # 信号弧
    $cx = [int]($size * 0.72); $cy = [int]($size * 0.70)
    $penS = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 90, 220, 180)), ([float]($size * 0.035))
    $penS.StartCap = 'Round'; $penS.EndCap = 'Round'
    $g.DrawArc($penS, ($cx - [int]($size * 0.07)), ($cy - [int]($size * 0.07)), [int]($size * 0.14), [int]($size * 0.14), 200, 140)
    $penS2 = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(180, 90, 220, 180)), ([float]($size * 0.03))
    $penS2.StartCap = 'Round'; $penS2.EndCap = 'Round'
    $g.DrawArc($penS2, ($cx - [int]($size * 0.12)), ($cy - [int]($size * 0.12)), [int]($size * 0.24), [int]($size * 0.24), 200, 140)

    $g.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

# ---------- 电视 Banner 320x180 ----------
function New-Banner($path) {
    $w = 320; $h = 180
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.TextRenderingHint = 'ClearTypeGridFit'

    $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect,
        [System.Drawing.Color]::FromArgb(255, 14, 20, 32),
        [System.Drawing.Color]::FromArgb(255, 6, 10, 18),
        20.0)
    $g.FillRectangle($bg, $rect)

    # 左侧蓝色竖条
    $bar = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(90, 74, 140, 255))
    $g.FillRectangle($bar, 0, 0, 6, $h)

    # 图标区（居中偏左）
    $iconSize = 92
    $iconPath = Join-Path $env:TEMP 'yd_banner_icon.png'
    New-Icon 256 $iconPath
    $icon = [System.Drawing.Image]::FromFile($iconPath)
    $g.DrawImage($icon, 26, [int](($h - $iconSize) / 2), $iconSize, $iconSize)
    $icon.Dispose()

    # 文字
    $fontBig = New-Object System.Drawing.Font('Segoe UI Semibold', 21, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $fontSm = New-Object System.Drawing.Font('Microsoft YaHei', 13, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $dim = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 124, 134, 148))

    $g.DrawString('YDScreenLink', $fontBig, $white, 132, 56)
    $g.DrawString('英达屏幕互联 · 接收端', $fontSm, $dim, 134, 88)

    $accent = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 90, 150, 255))
    $fontTag = New-Object System.Drawing.Font('Microsoft YaHei', 11, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
    $g.DrawString('投屏', $fontTag, $accent, 134, 112)

    $g.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

# ---------- 输出 ----------
New-Dir (Join-Path $resRoot 'drawable')
New-Dir (Join-Path $resRoot 'drawable-xhdpi')

New-Icon 192 (Join-Path $resRoot 'drawable\ic_launcher.png')
New-Banner (Join-Path $resRoot 'drawable-xhdpi\banner.png')

# 各密度 launcher 图标（同一张，系统会缩放，但按标准尺寸给更像样）
$sizes = @{ 'mipmap-mdpi' = 48; 'mipmap-hdpi' = 72; 'mipmap-xhdpi' = 96; 'mipmap-xxhdpi' = 144; 'mipmap-xxxhdpi' = 192 }
foreach ($k in $sizes.Keys) {
    $d = Join-Path $resRoot $k
    New-Dir $d
    New-Icon $sizes[$k] (Join-Path $d 'ic_launcher.png')
}

Write-Output "图标与 Banner 已生成到 $resRoot"
Get-ChildItem -Path $resRoot -Recurse -File | Select-Object FullName, Length | Format-Table -AutoSize