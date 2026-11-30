<#
.SYNOPSIS
    Reads the game's BepInEx log after a session and says whether SatelliteOverlay did what it should: the lines every
    start and every raid must have, each use of the flyout with what the focus guard did, and every warning.

.DESCRIPTION
    The log is <SPT>\BepInEx\LogOutput.log of the SPT the mod builds against (SptPath, see Directory.Build.props), or
    the one given with -Log. BepInEx writes it anew at each game start, so it covers one session. Exits 0 when nothing
    is wrong, 1 when something is (listed under "Problems"), 2 when the mod isn't in the log at all.

.EXAMPLE
    pwsh tools/check-log.ps1
.EXAMPLE
    pwsh tools/check-log.ps1 -Log D:\saved\LogOutput.log
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [string] $Log,
    [string] $SptPath
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Log) {
    $extra = @()
    if ($SptPath) { $extra += "-p:SptPath=$SptPath" }
    $spt = (dotnet msbuild (Join-Path $root 'Client\SatelliteOverlay.Client.csproj') -nologo @extra -getProperty:SptRoot).Trim()
    $Log = Join-Path $spt 'BepInEx\LogOutput.log'
}
if (-not (Test-Path $Log)) { throw "No log at $Log; pass -Log <LogOutput.log> (or -SptPath)." }

# [Info   :SatelliteOverlay] text; the source is right-aligned in BepInEx's columns, so a short one has spaces before it
$entry = '^\[(?<level>\w+)\s*:\s*(?<source>[^\]]+?)\]\s?(?<text>.*)$'
# (the game keeps the log open for writing while it runs)
$reader = [IO.StreamReader]::new([IO.File]::Open($Log, 'Open', 'Read', 'ReadWrite'))
try { $all = $reader.ReadToEnd() } finally { $reader.Dispose() }
$lines = foreach ($line in $all -split '\r?\n') {
    if ($line -match $entry) { [pscustomobject]@{ Level = $Matches.level; Source = $Matches.source; Text = $Matches.text } }
}
# (SPT's PatchManager logs under "SatelliteOverlay PatchManager")
$ours = @($lines | Where-Object { $_.Source -like 'SatelliteOverlay*' })
$file = Get-Item $Log
Write-Host "Log: $Log (written $($file.LastWriteTime.ToString('yyyy-MM-dd HH:mm')))"
if (-not $ours) {
    Write-Host 'SatelliteOverlay is not in this log: the mod did not load in this session.'
    exit 2
}

$problems = [Collections.Generic.List[string]]::new()
function Has([string] $prefix) { [bool]($ours | Where-Object { $_.Text.StartsWith($prefix) } | Select-Object -First 1) }
function Line([string] $prefix) { ($ours | Where-Object { $_.Text.StartsWith($prefix) } | Select-Object -First 1).Text }
function Mark([bool] $ok, [string] $what, [string] $problem) {
    Write-Host ('  {0}  {1}' -f ($(if ($ok) { 'ok' } else { '--' }), $what))
    if (-not $ok) { $problems.Add($problem) }
}

Write-Host "`nStart"
$loaded = $ours | Where-Object { $_.Text -match '^SatelliteOverlay (\S+) loaded$' } | Select-Object -First 1
Mark ([bool]$loaded) $(if ($loaded) { $loaded.Text } else { 'SatelliteOverlay <version> loaded' }) 'the mod did not finish loading (see its errors below)'
$serving = Line 'proxy: serving Satellite from '
Mark ([bool]$serving) $(if ($serving) { $serving } else { 'proxy: serving Satellite' }) 'the proxy did not start'
$blocker = Line 'game input blocker on InputManager.'
Mark ([bool]$blocker) $(if ($blocker) { $blocker } else { 'game input blocker on' }) "the game's input can't be held while the flyout is in use"
$mute = Line 'floor keys: the game doesn''t hear them'
Mark ([bool]$mute) $(if ($mute) { $mute } else { 'floor keys kept from the game' }) 'the game also hears the floor keys while the flyout is up'
Mark (Has 'flyout created, loading ') 'flyout created' 'no flyout (WebOverlay could not make it?)'
Mark (Has 'minimap created, loading ') 'minimap created' 'no minimap (WebOverlay could not make it?)'
foreach ($page in 'flyout', 'minimap') {
    $up = Has "${page}: Satellite's page is up with the adapter"
    $lacks = Line "${page}: Satellite's page lacks"
    Mark $up "${page}: Satellite's page is up with the adapter" $(if ($lacks) { "${page}: $lacks" } else { "the ${page}'s page never said hello (Satellite or the server not up?)" })
}

# Each raid from its "raid started" to the next one.
$raids = [Collections.Generic.List[object]]::new()
foreach ($line in $ours) {
    if ($line.Text -match '^raid started on (.+)$') {
        $raids.Add([pscustomobject]@{ Map = $Matches[1]; Lines = [Collections.Generic.List[string]]::new() })
    }
    elseif ($raids.Count) { $raids[$raids.Count - 1].Lines.Add($line.Text) }
}
Write-Host "`nRaids: $($raids.Count)"
if ($raids.Count) {
    $guard = Line "flyout: clicks in it don't take the keyboard"
    Mark ([bool]$guard) $(if ($guard) { $guard } else { 'flyout: focus guard on' }) 'the focus guard was never put on the flyout: clicks may take the keyboard from the game'
}
$number = 0
foreach ($raid in $raids) {
    $number++
    $flyoutShown = $raid.Lines -contains 'flyout shown for the raid, parked'
    $minimapShown = $raid.Lines -contains 'minimap shown for the raid'
    Write-Host ("  {0}. {1}: flyout {2}, minimap {3}" -f $number, $raid.Map, $(if ($flyoutShown) { 'shown' } else { 'NOT shown' }), $(if ($minimapShown) { 'shown' } else { 'NOT shown' }))
    if (-not $flyoutShown) { $problems.Add("raid $number ($($raid.Map)): the flyout was not shown for the raid") }
    if (-not $minimapShown) { $problems.Add("raid $number ($($raid.Map)): the minimap was not shown for the raid") }

    $peeks = @($raid.Lines | Where-Object { $_ -like 'flyout closed from PeekHeld*' }).Count
    $uses = @($raid.Lines | Where-Object { $_.StartsWith('flyout closed from Interactive (') })
    $why = $uses | ForEach-Object { if ($_ -match '^flyout closed from Interactive \((.+?)\) after') { $Matches[1] } } | Group-Object | ForEach-Object { "$($_.Name) $($_.Count)" }
    Write-Host ("     peeks {0}, uses {1}{2}" -f $peeks, $uses.Count, $(if ($why) { ' (closed by: ' + ($why -join ', ') + ')' } else { '' }))
    $use = 0
    foreach ($text in $uses) {
        $use++
        $presses = if ($text -match 'the page saw (\d+) mouse presses') { [int]$Matches[1] } else { 0 }
        $taken = if ($text -match '(\d+) clicks taken without activating') { [int]$Matches[1] } else { 0 }
        $refused = if ($text -match '(\d+) focus and (\d+) activation requests refused') { "refused: focus $($Matches[1]), activation $($Matches[2])" } else { 'nothing refused' }
        $letThrough = if ($text -match '(\d+) activations by a click let through') { [int]$Matches[1] } else { 0 }
        $seconds = if ($text -match 'after ([\d.]+) s') { $Matches[1] } else { '?' }
        Write-Host ("     use {0}: {1} s, presses {2}, clicks taken without activating {3}, {4}{5}" -f $use, $seconds, $presses, $taken, $refused, $(if ($letThrough) { ", activations by a click let through $letThrough" } else { '' }))
        if ($presses -gt 0 -and $taken -eq 0) { $problems.Add("raid $number, use ${use}: the page saw $presses presses, but no click was taken without activating: the focus guard failed") }
    }
    $floors = ($raid.Lines | Where-Object { $_ -like 'flyout closed from *' } | ForEach-Object { if ($_ -match 'floor key presses: (\d+)') { [int]$Matches[1] } } | Measure-Object -Sum).Sum
    if ($floors) { Write-Host "     floor keys pressed $floors times" }
    $toggles = @($raid.Lines | Where-Object { $_ -like 'minimap turned *' }).Count
    $zooms = @($raid.Lines | Where-Object { $_ -like 'minimap zoom [+-]*' }).Count
    if ($toggles -or $zooms) { Write-Host "     minimap toggled $toggles times, zoomed $zooms times" }
}

$costs = @($ours | Where-Object { $_.Text.StartsWith('cost summary') })
if ($costs) {
    Write-Host "`nCost of the minimap"
    $costs | ForEach-Object { "  $($_.Text)" }
}

Write-Host "`nWarnings and errors of SatelliteOverlay"
$bad = @($ours | Where-Object { $_.Level -in 'Warning', 'Error', 'Fatal' })
if ($bad) {
    $bad | Group-Object { "$($_.Level): $($_.Text)" } | ForEach-Object {
        Write-Host ('  {0}{1}' -f $_.Name, $(if ($_.Count -gt 1) { " (x$($_.Count))" } else { '' }))
    }
    $problems.Add("$($bad.Count) warnings or errors (above)")
}
else { Write-Host '  none' }

# Satellite's own: its reports cost the game too much (its "Updates per second" setting)
$slow = @($lines | Where-Object { $_.Source -eq 'Fums-Satellite' -and $_.Text.StartsWith('Slow for the game') })
if ($slow) {
    Write-Host "`nSatellite's own warnings that its reports are slow for the game: $($slow.Count) (Satellite's, not this mod's)"
    Write-Host "  last: $($slow[-1].Text)"
}

if ($problems.Count) {
    Write-Host "`nProblems"
    $problems | ForEach-Object { "  - $_" }
    exit 1
}
Write-Host "`nNothing wrong."
exit 0
