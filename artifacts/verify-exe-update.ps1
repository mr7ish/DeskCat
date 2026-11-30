$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class UpdateInput {
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X; public int Y; }
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
}
'@
if (Get-Process -Name DeskCraft -ErrorAction SilentlyContinue) {
    Write-Output 'SKIPPED: Existing DeskCraft instance is running; left untouched.'
    exit 0
}
$settingsPath = Join-Path $env:LOCALAPPDATA 'DeskCraft\settings.json'
$existed = Test-Path -LiteralPath $settingsPath
$original = if ($existed) { [IO.File]::ReadAllBytes($settingsPath) } else { $null }
$process = $null
function Find-Control($root, [string]$id) {
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    $control = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -eq $control) { throw ('Missing control: ' + $id) }
    return $control
}
function Select-Control($root, [string]$id) {
    (Find-Control $root $id).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 200
}
function Click-Control($root, [string]$id) {
    $control = Find-Control $root $id
    $bounds = $control.Current.BoundingRectangle
    $cursor = [UpdateInput+Point]::new()
    [UpdateInput]::GetCursorPos([ref]$cursor) | Out-Null
    [UpdateInput]::SetForegroundWindow([IntPtr]$root.Current.NativeWindowHandle) | Out-Null
    try {
        [UpdateInput]::SetCursorPos([int]($bounds.X + $bounds.Width / 2), [int]($bounds.Y + $bounds.Height / 2)) | Out-Null
        [UpdateInput]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
        [UpdateInput]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 450
    }
    finally { [UpdateInput]::SetCursorPos($cursor.X, $cursor.Y) | Out-Null }
}
try {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($settingsPath)) | Out-Null
    [IO.File]::WriteAllText($settingsPath, '{"FirstRunCompleted":true,"DockEnabled":true,"DockMode":"AutoHide","TaskbarFullyHidden":false,"Theme":"Light"}')
    $process = Start-Process -FilePath 'D:/code/desk-craft/artifacts/DeskCraft-win-x64/DeskCraft.exe' -WindowStyle Hidden -PassThru
    $conditions = [System.Windows.Automation.Condition[]]@(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id),
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, 'DeskCraft')
    )
    $condition = [System.Windows.Automation.AndCondition]::new($conditions)
    $root = $null
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        $process.Refresh()
        if ($process.HasExited) { throw ('Process exited: ' + $process.ExitCode) }
        $root = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
        if ($root) { break }
        Start-Sleep -Milliseconds 150
    }
    if (-not $root) { throw 'Main window did not appear.' }
    Select-Control $root 'DockNav'
    foreach ($name in @('DockHeightSlider','DockIconSlider','DockZoomSlider','DockOpacitySlider','DockEntriesList')) { Find-Control $root $name | Out-Null }
    Write-Output 'PASS: Dedicated Dock page and appearance controls load.'
    foreach ($mode in @(@('DockAlways','Always'), @('DockHidden','Hidden'), @('DockAuto','AutoHide'))) {
        Click-Control $root $mode[0]
        $state = Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($state.DockMode -ne $mode[1]) { throw ('Mode did not persist: ' + $mode[1]) }
    }
    Write-Output 'PASS: Three Dock display modes persist.'
    Select-Control $root 'DesktopNav'
    foreach ($name in @('TaskbarAlways','TaskbarAuto','TaskbarHidden')) { Find-Control $root $name | Out-Null }
    Write-Output 'PASS: Taskbar mode controls load; system state not changed.'
    Select-Control $root 'DockNav'
    Click-Control $root 'DockHidden'
    Write-Output 'PASS: Updated executable starts without a startup error.'
}
finally {
    if ($process) {
        $process.Refresh()
        if (-not $process.HasExited) { Stop-Process -Id $process.Id; $process.WaitForExit() }
        $process.Dispose()
    }
    if ($existed) { [IO.File]::WriteAllBytes($settingsPath, $original) }
    elseif (Test-Path -LiteralPath $settingsPath) { Remove-Item -LiteralPath $settingsPath }
    Write-Output 'RESTORED: Original user settings; startup registry, wallpaper and taskbar settings untouched.'
}
