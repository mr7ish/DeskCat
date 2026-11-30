$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$sources = [ordered]@{
    'wallpaper-active' = 'd6d89154-8917-43fd-8458-889adb7b8edd'
    'wallpaper-inactive' = '6a5f1160-1b7f-4e01-b398-f252026ea71e'
    'dock-active' = '5499039b-e472-452e-b6fe-a4a5a77f338b'
    'dock-inactive' = '9b328eb3-fb49-4d60-be74-40a1f81fd5f8'
    'settings-active' = '6e455e2d-2a92-45c5-872c-fab14991e426'
    'settings-inactive' = '92c1f75c-d333-444f-86cd-c3e6b44009ea'
    'desktop-active' = '70f19a10-6213-4f25-805e-6b6ff37315b4'
    'desktop-inactive' = 'e522e5c9-10c2-4404-9e1f-5cd29d91b9f4'
}
$destination = Join-Path $PSScriptRoot '../Assets/Navigation'
[IO.Directory]::CreateDirectory($destination) | Out-Null
foreach ($item in $sources.GetEnumerator()) {
    $sourcePath = Join-Path $env:TEMP ('codex-clipboard-' + $item.Value + '.png')
    $source = [Drawing.Bitmap]::new($sourcePath)
    try {
        $left = $source.Width; $top = $source.Height; $right = 0; $bottom = 0
        for ($y = 0; $y -lt $source.Height; $y++) {
            for ($x = 0; $x -lt $source.Width; $x++) {
                $pixel = $source.GetPixel($x,$y)
                if ($pixel.R -lt 180 -and $pixel.A -gt 0) {
                    $left = [Math]::Min($left,$x); $top = [Math]::Min($top,$y)
                    $right = [Math]::Max($right,$x); $bottom = [Math]::Max($bottom,$y)
                }
            }
        }
        if ($left -gt $right) { throw ('No icon pixels: ' + $sourcePath) }
        $left = [Math]::Max(0,$left-1); $top = [Math]::Max(0,$top-1)
        $right = [Math]::Min($source.Width-1,$right+1); $bottom = [Math]::Min($source.Height-1,$bottom+1)
        $crop = [Drawing.Bitmap]::new($right-$left+1,$bottom-$top+1)
        $background = $source.GetPixel(0,0).R
        try {
            for ($y = 0; $y -lt $crop.Height; $y++) {
                for ($x = 0; $x -lt $crop.Width; $x++) {
                    $pixel = $source.GetPixel($left+$x,$top+$y)
                    $alpha = [int][Math]::Round([Math]::Clamp(($background - $pixel.R) / ($background - 70.0),0.0,1.0)*255)
                    $crop.SetPixel($x,$y,[Drawing.Color]::FromArgb($alpha,255,255,255))
                }
            }
            $output = [Drawing.Bitmap]::new(64,64)
            $graphics = [Drawing.Graphics]::FromImage($output)
            try {
                $graphics.Clear([Drawing.Color]::Transparent)
                $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $scale = 60.0 / [Math]::Max($crop.Width,$crop.Height)
                $width = [single]($crop.Width*$scale); $height = [single]($crop.Height*$scale)
                $graphics.DrawImage($crop,[Drawing.RectangleF]::new((64-$width)/2,(64-$height)/2,$width,$height))
                $output.Save((Join-Path $destination ($item.Key+'.png')),[Drawing.Imaging.ImageFormat]::Png)
            } finally { $graphics.Dispose(); $output.Dispose() }
        } finally { $crop.Dispose() }
    } finally { $source.Dispose() }
}
'Prepared eight centered, transparent navigation icon masks.'
