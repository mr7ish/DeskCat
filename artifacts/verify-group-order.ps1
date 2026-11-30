$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot 'DeskCraft-win-x64/DeskCraft.dll'))
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
function Empty-Object([string]$name) { return [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($assembly.GetType($name)) }
$store = Empty-Object 'DeskCraft.Services.SettingsStore'
$settings = [Activator]::CreateInstance($assembly.GetType('DeskCraft.Models.AppSettings'))
$settings.DockGroups.Clear()
foreach ($group in @('默认','工作','娱乐')) { $settings.DockGroups.Add($group) }
foreach ($item in @(@('a','工作'),@('b','工作'),@('c','娱乐'))) {
 $entry = [Activator]::CreateInstance($assembly.GetType('DeskCraft.Models.DockEntry'))
 $entry.Id = $item[0]; $entry.Name = $item[0]; $entry.Target = 'C:\test\' + $item[0] + '.exe'; $entry.Group = $item[1]
 $settings.DockEntries.Add($entry)
}
$store.GetType().GetField('gate',$flags).SetValue($store,[object]::new())
$store.GetType().GetField('filePath',$flags).SetValue($store,(Join-Path $PSScriptRoot 'group-verification-settings.json'))
$store.GetType().GetField('settings',$flags).SetValue($store,$settings)
$app = Empty-Object 'DeskCraft.App'
$app.GetType().GetField('<Store>k__BackingField',$flags).SetValue($app,$store)
$dock = Empty-Object 'DeskCraft.Services.DockService'
$dock.GetType().GetField('app',$flags).SetValue($dock,$app)
$dock.MoveGroup('娱乐','工作')
if (($dock.Entries.Id -join ',') -ne 'c,a,b') { throw 'Group reorder failed' }
$dock.Move('b','a','工作')
if (($dock.Entries.Id -join ',') -ne 'c,b,a') { throw 'Entry reorder failed' }
$dock.Move('a',$null,'娱乐')
if (($dock.Entries.Id -join ',') -ne 'c,a,b') { throw 'Cross-group move failed' }
$dock.RenameGroup('娱乐','休闲')
if ($dock.Entries[0].Group -ne '休闲') { throw 'Rename failed' }
$dock.RemoveGroup('休闲')
if (($dock.Entries | Where-Object Group -eq '默认').Count -ne 2) { throw 'Group delete lost entries' }
$expectedOrder = $dock.Entries.Id -join ','
$store.Export((Join-Path $PSScriptRoot 'group-verification-export.json'))
$store.Import((Join-Path $PSScriptRoot 'group-verification-export.json'))
if (($dock.Entries.Id -join ',') -ne $expectedOrder) { throw 'Configuration round trip changed order' }
'PASS: Whole-group reorder, entry reorder, cross-group move, rename, safe group removal and configuration round trip.'
