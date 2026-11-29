<#
.SYNOPSIS
Samples, once a second, the CPU and GPU use of the game, of its WebView2 processes (WebOverlay's browser, which draws
the minimap and the flyout) and of DWM, into a CSV.

.DESCRIPTION
Pairs with the mod's "Measure the minimap's cost" setting: its log lines carry the same wall-clock times, so each
step of the measurement can be matched with the browser's own cost, which the game's frame times don't show when the
game has GPU or CPU to spare.

Columns: time; cpu_* in ms of CPU time per second (1000 = one core busy; cpu_dwm stays 0 without admin rights); gpu_* in percent, summed over the GPU's
engines (the game's own 3D work shows as graphics_1 on some GPUs, so all engines are summed).

.EXAMPLE
pwsh -NoProfile -File tools/sample-usage.ps1 -Out C:/Temp/usage.csv -Seconds 300
#>
param(
    [string]$Out = (Join-Path (Get-Location) 'usage.csv'),
    [int]$Seconds = 600
)

$ErrorActionPreference = 'Stop'
$game = Get-Process EscapeFromTarkov
$dwm = (Get-Process dwm | Select-Object -First 1).Id

# every process the game started, and theirs
function Get-Descendants([int]$root) {
    $all = Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId
    $found = [System.Collections.Generic.HashSet[int]]::new()
    $frontier = @($root)
    while ($frontier.Count) {
        $next = @()
        foreach ($parent in $frontier) {
            foreach ($p in $all) {
                if ($p.ParentProcessId -eq $parent -and $found.Add([int]$p.ProcessId)) { $next += [int]$p.ProcessId }
            }
        }
        $frontier = $next
    }
    , [int[]]@($found)
}

function Get-CpuMs([int[]]$ids) {
    $sum = 0.0
    foreach ($id in $ids) {
        $p = Get-Process -Id $id -ErrorAction SilentlyContinue
        if ($p) { $sum += $p.TotalProcessorTime.TotalMilliseconds }
    }
    $sum
}

'time,cpu_game,cpu_webview,cpu_dwm,gpu_game,gpu_webview,gpu_dwm' | Set-Content -Path $Out -Encoding utf8
$end = (Get-Date).AddSeconds($Seconds)
$last = $null
while ((Get-Date) -lt $end -and -not $game.HasExited) {
    # the browser's processes can change (a page reloads), so they are looked up again every 30 samples
    $web = Get-Descendants $game.Id
    $webSet = [System.Collections.Generic.HashSet[int]]::new($web)
    Get-Counter '\GPU Engine(*)\Utilization Percentage' -SampleInterval 1 -MaxSamples 30 -ErrorAction SilentlyContinue | ForEach-Object {
        $gpu = @{ game = 0.0; web = 0.0; dwm = 0.0 }
        foreach ($s in $_.CounterSamples) {
            if ($s.InstanceName -notmatch '^pid_(\d+)_') { continue }
            $id = [int]$Matches[1]
            if ($id -eq $game.Id) { $gpu.game += $s.CookedValue }
            elseif ($id -eq $dwm) { $gpu.dwm += $s.CookedValue }
            elseif ($webSet.Contains($id)) { $gpu.web += $s.CookedValue }
        }
        $now = [pscustomobject]@{ at = Get-Date; game = Get-CpuMs @($game.Id); web = Get-CpuMs $web; dwm = Get-CpuMs @($dwm) }
        if ($last) {
            $span = ($now.at - $last.at).TotalSeconds
            $line = '{0:HH:mm:ss.fff},{1:0},{2:0},{3:0},{4:0.0},{5:0.0},{6:0.0}' -f $now.at,
                (($now.game - $last.game) / $span), (($now.web - $last.web) / $span), (($now.dwm - $last.dwm) / $span),
                $gpu.game, $gpu.web, $gpu.dwm
            Add-Content -Path $Out -Value ([string]::Format([cultureinfo]::InvariantCulture, '{0}', $line))
        }
        $last = $now
    }
}
