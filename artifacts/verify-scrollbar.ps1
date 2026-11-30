$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot 'DeskCraft-win-x64/DeskCraft.dll'))
$app = [Windows.Application]::new()
$app.Resources.MergedDictionaries.Add([Windows.ResourceDictionary]::new())
$styles = [Windows.Application]::LoadComponent([Uri]::new('/DeskCraft;component/Themes/Controls.xaml', [UriKind]::Relative))
$app.Resources.MergedDictionaries.Add($styles)
foreach ($key in @('CardBrush','WindowBrush','BorderBrush','TextBrush','MutedBrush','SelectedBrush')) { $app.Resources[$key] = [Windows.Media.Brushes]::Gray }
$scroll = [Windows.Controls.ScrollViewer]::new()
$scroll.Style = $styles[[Windows.Controls.ScrollViewer]]
$scroll.VerticalScrollBarVisibility = 'Auto'
$scroll.HorizontalScrollBarVisibility = 'Disabled'
$content = [Windows.Controls.Border]::new()
$content.Height = 1600
$scroll.Content = $content
$scroll.Measure([Windows.Size]::new(400,400))
$scroll.Arrange([Windows.Rect]::new(0,0,400,400))
$scroll.UpdateLayout()
$bar = $scroll.Template.FindName('PART_VerticalScrollBar',$scroll)
if ($bar.ActualWidth -ne 6) { throw "Unexpected scrollbar width: $($bar.ActualWidth)" }
$bar.ApplyTemplate() | Out-Null
$thumb = $bar.Template.FindName('ScrollThumb',$bar)
if ($thumb.ActualWidth -ne 6) { throw "Unexpected thumb width: $($thumb.ActualWidth)" }
$scroll.ScrollToVerticalOffset(300)
$scroll.UpdateLayout()
if ($scroll.VerticalOffset -ne 300) { throw 'Scrolling failed' }
'PASS: Published resource template renders 6-DIP scrollbar and thumb; scrolling works.'
$app.Shutdown()
