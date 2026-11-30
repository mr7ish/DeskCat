Add-Type -AssemblyName System.Drawing

$outputPath = Join-Path $PSScriptRoot 'DeskCraft-ui-preview.png'
$bitmap = [System.Drawing.Bitmap]::new(1500, 1000)
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
$graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$graphics.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit

function Brush([string]$color) {
    return [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml($color))
}

function RoundedPath([float]$left, [float]$top, [float]$width, [float]$height, [float]$radius) {
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $diameter = $radius * 2
    $path.AddArc($left, $top, $diameter, $diameter, 180, 90)
    $path.AddArc($left + $width - $diameter, $top, $diameter, $diameter, 270, 90)
    $path.AddArc($left + $width - $diameter, $top + $height - $diameter, $diameter, $diameter, 0, 90)
    $path.AddArc($left, $top + $height - $diameter, $diameter, $diameter, 90, 90)
    $path.CloseFigure()
    return $path
}

function Box([float]$left, [float]$top, [float]$width, [float]$height, [string]$color, [float]$radius = 12, [string]$border = '') {
    $path = RoundedPath $left $top $width $height $radius
    $fill = Brush $color
    $graphics.FillPath($fill, $path)
    if ($border) {
        $pen = [System.Drawing.Pen]::new([System.Drawing.ColorTranslator]::FromHtml($border), 1)
        $graphics.DrawPath($pen, $path)
        $pen.Dispose()
    }
    $fill.Dispose()
    $path.Dispose()
}

function Label([string]$value, [float]$left, [float]$top, [float]$size = 16, [string]$color = '#242424', [bool]$bold = $false) {
    $style = [System.Drawing.FontStyle]::Regular
    if ($bold) { $style = [System.Drawing.FontStyle]::Bold }
    $font = [System.Drawing.Font]::new('Microsoft YaHei UI', $size, $style, [System.Drawing.GraphicsUnit]::Pixel)
    $fill = Brush $color
    $graphics.DrawString($value, $font, $fill, $left, $top)
    $font.Dispose()
    $fill.Dispose()
}

function Line([float]$startX, [float]$startY, [float]$endX, [float]$endY, [string]$color = '#deded9', [float]$width = 1) {
    $pen = [System.Drawing.Pen]::new([System.Drawing.ColorTranslator]::FromHtml($color), $width)
    $graphics.DrawLine($pen, $startX, $startY, $endX, $endY)
    $pen.Dispose()
}

function Circle([float]$left, [float]$top, [float]$diameter, [string]$color) {
    $fill = Brush $color
    $graphics.FillEllipse($fill, $left, $top, $diameter, $diameter)
    $fill.Dispose()
}

function Mountain([string]$color, [float[]]$coordinates) {
    $points = [System.Drawing.PointF[]]::new($coordinates.Length / 2)
    for ($index = 0; $index -lt $points.Length; $index++) {
        $points[$index] = [System.Drawing.PointF]::new($coordinates[$index * 2], $coordinates[$index * 2 + 1])
    }
    $fill = Brush $color
    $graphics.FillPolygon($fill, $points)
    $fill.Dispose()
}

function Toggle([float]$left, [float]$top) {
    Box $left $top 46 26 '#292929' 13
    Circle ($left + 23) ($top + 3) 20 '#ffffff'
}

$graphics.Clear([System.Drawing.ColorTranslator]::FromHtml('#e9e9e5'))
Box 42 42 1416 914 '#deded9' 20
Box 40 34 1416 914 '#fdfdfc' 18 '#d5d5d0'
$frameClip = RoundedPath 41 35 1414 912 17
$graphics.SetClip($frameClip)
$sidebarFill = Brush '#f1f1ee'
$graphics.FillRectangle($sidebarFill, 41, 35, 238, 912)
$sidebarFill.Dispose()
$graphics.ResetClip()
$frameClip.Dispose()

Box 63 57 29 29 '#252525' 8
Label 'D' 69 57 21 '#ffffff' $true
Label 'DeskCat' 103 59 18 '#262626' $true
Label '桌面工坊' 66 106 12 '#8a8a83'
Line 1310 70 1323 70 '#74746e'
Line 1361 64 1373 64 '#74746e'
Line 1373 64 1373 76 '#74746e'
Line 1373 76 1361 76 '#74746e'
Line 1361 76 1361 64 '#74746e'
Line 1411 64 1423 76 '#74746e'
Line 1423 64 1411 76 '#74746e'

Box 56 157 207 46 '#e3e3df' 9
Box 74 172 18 15 '#e3e3df' 3 '#50504b'
Line 77 184 82 179 '#50504b'
Line 82 179 87 184 '#50504b'
Circle 86 175 3 '#50504b'
Label '壁纸' 107 167 16 '#242424' $true
Box 75 228 16 13 '#f1f1ee' 2 '#767670'
Line 83 241 83 246 '#767670'
Line 78 246 88 246 '#767670'
Label '桌面图标' 107 222 16 '#686862'
Circle 76 280 15 '#f1f1ee'
Box 75 282 17 14 '#f1f1ee' 4 '#767670'
Circle 81 286 5 '#767670'
Label '设置' 107 277 16 '#686862'

Line 63 817 254 817 '#ddddd7'
Circle 72 844 7 '#718a71'
Label '正在托盘中运行' 89 836 13 '#696962'
Label '关闭窗口后仍可自动换壁纸' 71 868 11 '#93938c'
Label 'DeskCat  /  Windows 11' 71 910 11 '#96968e'

Label '壁纸' 325 123 30 '#202020' $true
Label '每次登录，遇见一张新风景。' 327 170 15 '#85857d'
Box 1231 132 177 43 '#282828' 10
Label '↻' 1250 139 22 '#ffffff'
Label '下一张壁纸' 1284 142 15 '#ffffff' $true

$wallpaperClip = RoundedPath 328 220 1080 339 14
$graphics.SetClip($wallpaperClip)
$skyRect = [System.Drawing.Rectangle]::new(328, 220, 1080, 339)
$sky = [System.Drawing.Drawing2D.LinearGradientBrush]::new($skyRect, [System.Drawing.ColorTranslator]::FromHtml('#d3dad4'), [System.Drawing.ColorTranslator]::FromHtml('#f1e5cb'), 90)
$graphics.FillRectangle($sky, $skyRect)
$sky.Dispose()
Circle 1104 260 66 '#f8efd7'
Mountain '#c1c9bd' @(328,418, 424,382, 525,408, 648,345, 758,386, 900,331, 1020,377, 1171,327, 1303,389, 1408,367, 1408,559, 328,559)
Mountain '#9eaea0' @(328,458, 446,410, 563,443, 708,399, 836,453, 979,388, 1120,431, 1240,406, 1408,441, 1408,559, 328,559)
Mountain '#788e80' @(328,487, 448,463, 607,500, 742,452, 879,489, 1004,449, 1152,485, 1290,463, 1408,496, 1408,559, 328,559)
Mountain '#4f6d60' @(328,539, 483,502, 633,541, 798,517, 925,548, 1101,501, 1252,526, 1408,505, 1408,559, 328,559)
$graphics.ResetClip()
$wallpaperClip.Dispose()
Box 348 239 93 27 '#f3f3e9' 13
Label '当前壁纸' 363 244 12 '#4d5c50'
Label '山间薄雾.jpg' 351 510 20 '#ffffff' $true
Label '填充  ·  应用于所有显示器' 1166 523 12 '#eef1eb'

Circle 331 582 6 '#7d927b'
Label '本轮已使用 12 / 36 张' 345 574 13 '#73736b'
Label '一轮内不重复，用完后重新随机' 1170 574 12 '#8c8c83'

Label '壁纸文件夹' 328 627 14 '#373731' $true
Box 328 659 1080 68 '#f8f8f5' 11 '#e6e6df'
Box 350 680 24 19 '#f8f8f5' 3 '#85857b'
Line 350 679 350 676 '#85857b'
Line 350 676 361 676 '#85857b'
Label 'D:\Pictures\Wallpapers' 392 673 16 '#45453f'
Label '36 张图片 · 仅当前目录' 393 697 11 '#929289'
Box 1305 677 83 32 '#fdfdfb' 8 '#ddddd6'
Label '更改' 1330 683 13 '#505049'

Box 328 756 527 116 '#fdfdfb' 12 '#e4e4dd'
Label '桌面图标' 351 778 16 '#383831' $true
Label '显示全部桌面图标' 351 814 13 '#85857a'
Toggle 783 783
Box 878 756 530 116 '#fdfdfb' 12 '#e4e4dd'
Label '登录后自动换壁纸' 901 778 16 '#383831' $true
Label '开机自启动，普通重开不切换' 901 814 13 '#85857a'
Toggle 1336 783

Label '本地运行，无需联网' 329 906 12 '#9b9b91'
Label '右键托盘图标，也能快速切换' 1209 906 12 '#9b9b91'
$bitmap.Save($outputPath, [System.Drawing.Imaging.ImageFormat]::Png)
$graphics.Dispose()
$bitmap.Dispose()
Write-Output $outputPath
