param([string]$Source = 'C:/Users/BigFish/Desktop/DeskCat品牌标识指南展板 - 副本.png')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$destination = Join-Path $PSScriptRoot '../Assets/Brand'
[IO.Directory]::CreateDirectory($destination) | Out-Null
$sheet = [Drawing.Bitmap]::new($Source)

function Extract-Mark([string]$name, [Drawing.Rectangle]$rectangle) {
    $bitmap = $sheet.Clone($rectangle, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    # Remove only the connected pale board background; enclosed cream artwork stays intact.
    $visited = [bool[]]::new($bitmap.Width * $bitmap.Height)
    $queue = [Collections.Generic.Queue[int]]::new()
    for ($x = 0; $x -lt $bitmap.Width; $x++) { $queue.Enqueue($x); $queue.Enqueue(($bitmap.Height-1)*$bitmap.Width+$x) }
    for ($y = 0; $y -lt $bitmap.Height; $y++) { $queue.Enqueue($y*$bitmap.Width); $queue.Enqueue($y*$bitmap.Width+$bitmap.Width-1) }
    while ($queue.Count -gt 0) {
        $index = $queue.Dequeue()
        if ($visited[$index]) { continue }
        $visited[$index] = $true
        $x = $index % $bitmap.Width; $y = [int][Math]::Floor($index / $bitmap.Width)
        $pixel = $bitmap.GetPixel($x,$y)
        if ($pixel.R -lt 195 -or $pixel.G -lt 195 -or $pixel.B -lt 185) { continue }
        $bitmap.SetPixel($x,$y,[Drawing.Color]::Transparent)
        if ($x -gt 0) { $queue.Enqueue($index-1) }; if ($x+1 -lt $bitmap.Width) { $queue.Enqueue($index+1) }
        if ($y -gt 0) { $queue.Enqueue($index-$bitmap.Width) }; if ($y+1 -lt $bitmap.Height) { $queue.Enqueue($index+$bitmap.Width) }
    }
    $bitmap.Save((Join-Path $destination ($name+'.png')),[Drawing.Imaging.ImageFormat]::Png)
    return $bitmap
}

function Write-Icon([Drawing.Bitmap]$sourceImage, [string]$name, [int[]]$sizes) {
    $frames = [Collections.Generic.List[byte[]]]::new()
    foreach ($size in $sizes) {
        $bitmap = [Drawing.Bitmap]::new($size,$size)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $memory = [IO.MemoryStream]::new()
        try {
            $graphics.Clear([Drawing.Color]::Transparent)
            $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $scale = $size / [double][Math]::Max($sourceImage.Width,$sourceImage.Height)
            $width = [single]($sourceImage.Width*$scale); $height = [single]($sourceImage.Height*$scale)
            $graphics.DrawImage($sourceImage,[Drawing.RectangleF]::new(($size-$width)/2,($size-$height)/2,$width,$height))
            $bitmap.Save($memory,[Drawing.Imaging.ImageFormat]::Png)
            $frames.Add($memory.ToArray())
        } finally { $graphics.Dispose(); $bitmap.Dispose(); $memory.Dispose() }
    }
    $file = [IO.File]::Create((Join-Path $destination ($name+'.ico')))
    $writer = [IO.BinaryWriter]::new($file)
    try {
        $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
        $offset = 6 + 16*$sizes.Count
        for ($i = 0; $i -lt $sizes.Count; $i++) {
            $sizeByte = if ($sizes[$i] -eq 256) { 0 } else { $sizes[$i] }
            $writer.Write([byte]$sizeByte); $writer.Write([byte]$sizeByte); $writer.Write([byte]0); $writer.Write([byte]0)
            $writer.Write([uint16]1); $writer.Write([uint16]32); $writer.Write([uint32]$frames[$i].Length); $writer.Write([uint32]$offset)
            $offset += $frames[$i].Length
        }
        foreach ($frame in $frames) { $writer.Write($frame) }
    } finally { $writer.Dispose(); $file.Dispose() }
}

try {
    $primary = Extract-Mark 'primary-logo' ([Drawing.Rectangle]::new(228,89,1093,261))
    $appIcon = Extract-Mark 'app-icon' ([Drawing.Rectangle]::new(190,419,297,285))
    $small = Extract-Mark 'small-mark-32' ([Drawing.Rectangle]::new(934,492,161,128))
    try {
        Write-Icon $appIcon 'app-icon' @(16,24,32,48,64,128,256)
        Write-Icon $small 'title-mark' @(16,20,24,32,40,48,64)
    } finally { $primary.Dispose(); $appIcon.Dispose(); $small.Dispose() }
} finally { $sheet.Dispose() }
'Extracted original PRIMARY LOGO, APP ICON and 32px SMALL-SIZE MARK.'
