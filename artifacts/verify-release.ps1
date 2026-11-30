$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ReleaseCapture {
    [StructLayout(LayoutKind.Sequential)] public struct Bounds { public int Left; public int Top; public int Right; public int Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Bounds bounds);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr destination, uint flags);
}
'@
$workspace = 'D:/code/desk-craft'
$executable = Join-Path $workspace 'artifacts\DeskCraft-win-x64\DeskCraft.exe'
$outputDirectory = Join-Path $workspace 'artifacts\verification-release'
$settingsPath = Join-Path $env:LOCALAPPDATA 'DeskCraft\settings.json'
$runPath = 'Software\Microsoft\Windows\CurrentVersion\Run'
$process = $null
$settingsExisted = Test-Path -LiteralPath $settingsPath
$settingsBytes = if ($settingsExisted) { [IO.File]::ReadAllBytes($settingsPath) } else { $null }
$registry = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($runPath)
$startupExisted = $null -ne $registry -and $registry.GetValueNames() -contains 'DeskCraft'
$startupValue = if ($startupExisted) { $registry.GetValue('DeskCraft') } else { $null }
$startupKind = if ($startupExisted) { $registry.GetValueKind('DeskCraft') } else { $null }
if ($registry) { $registry.Dispose() }
if (Get-Process -Name DeskCraft -ErrorAction SilentlyContinue) { throw 'An existing DeskCraft instance is running; verification will not modify it.' }
[IO.Directory]::CreateDirectory($outputDirectory) | Out-Null

function Find-Window([string]$name) {
    $conditions = [System.Windows.Automation.Condition[]]@(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id),
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    )
    $condition = [System.Windows.Automation.AndCondition]::new($conditions)
    for ($attempt = 0; $attempt -lt 50; $attempt++) {
        $process.Refresh()
        if ($process.HasExited) { throw ('Application exited: ' + $process.ExitCode) }
        $window = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
        if ($null -ne $window) { return $window }
        Start-Sleep -Milliseconds 100
    }
    throw ('Window not found: ' + $name)
}

function Find-Control($root, [string]$value, [bool]$byName = $false) {
    $property = if ($byName) { [System.Windows.Automation.AutomationElement]::NameProperty } else { [System.Windows.Automation.AutomationElement]::AutomationIdProperty }
    $condition = [System.Windows.Automation.PropertyCondition]::new($property, $value)
    $control = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -eq $control) { throw ('Control not found: ' + $value) }
    return $control
}

function Select-Control($root, [string]$id) {
    (Find-Control $root $id).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 200
}

function Invoke-Control($root, [string]$name) {
    (Find-Control $root $name $true).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Capture-Window($window, [string]$name) {
    Start-Sleep -Milliseconds 250
    $handle = [IntPtr]$window.Current.NativeWindowHandle
    $bounds = [ReleaseCapture+Bounds]::new()
    if (-not [ReleaseCapture]::GetWindowRect($handle, [ref]$bounds)) { throw 'Window capture bounds unavailable.' }
    $bitmap = [System.Drawing.Bitmap]::new(($bounds.Right - $bounds.Left), ($bounds.Bottom - $bounds.Top))
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $device = $graphics.GetHdc()
    try { if (-not [ReleaseCapture]::PrintWindow($handle, $device, 2)) { throw 'Window capture failed.' } }
    finally { $graphics.ReleaseHdc($device) }
    $bitmap.Save((Join-Path $outputDirectory $name), [System.Drawing.Imaging.ImageFormat]::Png)
    $graphics.Dispose()
    $bitmap.Dispose()
}

try {
    $process = Start-Process -FilePath $executable -WindowStyle Hidden -PassThru
    $main = Find-Window 'DeskCraft'
    Write-Output 'PASS: Self-contained application starts.'
    Select-Control $main 'DesktopNav'
    $taskbar = Find-Control $main 'TaskbarAutoHideSwitch'
    Write-Output ('PASS: Desktop/taskbar page loads; taskbar control enabled = ' + $taskbar.Current.IsEnabled)
    Capture-Window $main 'desktop-taskbar.png'
    Select-Control $main 'SettingsNav'
    foreach ($theme in @('Light','Dark','System')) {
        Select-Control $main ($theme + 'Theme')
        $settings = Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($settings.Theme -ne $theme) { throw ('Theme not persisted: ' + $theme) }
        Write-Output ('PASS: Theme ' + $theme)
    }
    Select-Control $main 'DarkTheme'
    Capture-Window $main 'settings-dark.png'
    Invoke-Control $main '显示 Dock'
    $dock = Find-Window 'DeskCraft Dock'
    Invoke-Control $dock '收纳箱 · 双击其中的入口打开'
    $collection = Find-Window 'DeskCraft 收纳箱'
    Find-Control $collection 'EntriesList' | Out-Null
    Capture-Window $collection 'collection-dark.png'
    Write-Output 'PASS: Dock opens collection window and loads its list.'
    $collection.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    Invoke-Control $main '显示 Dock'
    $dock = Find-Window 'DeskCraft Dock'
    Capture-Window $dock 'dock-dark.png'
    $toggle = (Find-Control $main 'DockSwitch').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $toggle.Toggle()
    Start-Sleep -Milliseconds 200
    $settings = Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($settings.DockEnabled) { throw 'Dock disabled state not persisted.' }
    $toggle.Toggle()
    Start-Sleep -Milliseconds 200
    $settings = Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if (-not $settings.DockEnabled) { throw 'Dock enabled state not persisted.' }
    Write-Output 'PASS: Dock enable/disable persists.'
    $second = Start-Process -FilePath $executable -WindowStyle Hidden -PassThru
    try {
        if (-not $second.WaitForExit(7000) -or $second.ExitCode -ne 0) { throw 'Second instance did not exit successfully.' }
    }
    finally { if (-not $second.HasExited) { Stop-Process -Id $second.Id }; $second.Dispose() }
    Write-Output 'PASS: Single-instance activation.'
    $main.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    Start-Sleep -Milliseconds 350
    $process.Refresh()
    if ($process.HasExited) { throw 'Closing main window exited the application.' }
    Write-Output 'PASS: Closing settings keeps application running.'
    Write-Output ('SCREENSHOTS: ' + $outputDirectory)
}
finally {
    if ($process) {
        $process.Refresh()
        if (-not $process.HasExited) { Stop-Process -Id $process.Id; $process.WaitForExit() }
        $process.Dispose()
    }
    if ($settingsExisted) { [IO.File]::WriteAllBytes($settingsPath, $settingsBytes) }
    elseif (Test-Path -LiteralPath $settingsPath) { Remove-Item -LiteralPath $settingsPath }
    $registry = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($runPath)
    try {
        if ($startupExisted) { $registry.SetValue('DeskCraft', $startupValue, $startupKind) }
        else { $registry.DeleteValue('DeskCraft', $false) }
    }
    finally { $registry.Dispose() }
    Write-Output 'RESTORED: Original configuration and startup entry. Wallpaper/taskbar/icon state not changed.'
}
