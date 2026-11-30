Add-Type -AssemblyName System.Drawing
$destination = Join-Path (Split-Path $PSScriptRoot -Parent) 'Wallpapers'
[IO.Directory]::CreateDirectory($destination) | Out-Null
$palettes = @(
    @{ Name='01-morning-mist'; Sky='#C7D8DD'; Horizon='#F5EAD1'; Layers=@('#9DBCB9','#719B99','#477B7B','#285B63'); Sun='#FFF1CF' },
    @{ Name='02-dusk-dunes'; Sky='#BFB7D4'; Horizon='#F1C7AA'; Layers=@('#C39AA0','#AA7B8D','#875E7D','#57445F'); Sun='#FFE3BF' },
    @{ Name='03-midnight-ridges'; Sky='#16283F'; Horizon='#52677F'; Layers=@('#465E77','#354B67','#283B58','#172842'); Sun='#D5E4E9' }
)
foreach ($palette in $palettes) {
    $bitmap = [Drawing.Bitmap]::new(2560,1440)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $sky = [Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(0,0,2560,1440), [Drawing.ColorTranslator]::FromHtml($palette.Sky), [Drawing.ColorTranslator]::FromHtml($palette.Horizon), 90)
    $graphics.FillRectangle($sky,0,0,2560,1440)
    $sun = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($palette.Sun))
    $graphics.FillEllipse($sun,1810,260,140,140)
    for ($layer=0; $layer -lt 4; $layer++) {
        $points = [Collections.Generic.List[Drawing.PointF]]::new()
        $points.Add([Drawing.PointF]::new(0,1440))
        for ($x=0; $x -le 2560; $x+=16) {
            $y=770 + $layer*135 + [Math]::Sin($x/390.0 + $layer*1.3)*95 + [Math]::Cos($x/185.0 + $layer)*28
            $points.Add([Drawing.PointF]::new($x,$y))
        }
        $points.Add([Drawing.PointF]::new(2560,1440))
        $fill = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($palette.Layers[$layer]))
        $graphics.FillPolygon($fill,$points.ToArray())
        $fill.Dispose()
    }
    $bitmap.Save((Join-Path $destination ($palette.Name+'.jpg')), [Drawing.Imaging.ImageFormat]::Jpeg)
    $sun.Dispose(); $sky.Dispose(); $graphics.Dispose(); $bitmap.Dispose()
}
Write-Output 'Created three original 2560x1440 landscape wallpapers.'
