<#
.SYNOPSIS
Samples, once a second, the CPU and GPU use of the game, of its WebView2 processes (WebOverlay's browser, which draws
the minimap and the flyout) and of DWM, into a CSV.

.DESCRIPTION
Pairs with the mod's "Measure the cost of the minimap" setting: its log lines carry the same wall-clock times, so each
step of the measurement can be matched with the browser's own cost, which the game's frame times don't show when the
game has GPU or CPU to spare.

Columns: time; cpu_* in ms of CPU time per second (1000 = one core busy; cpu_dwm stays 0 without admin rights); gpu_* in percent, summed over the GPU's
engines (the game's own 3D work shows as graphics_1 on some GPUs, so all engines are summed). Numbers have a decimal
point whatever the PC's language.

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

# The GPU's use by engine and process. Windows translates counter names into its own language, and Get-Counter takes
# only the translated ones; PdhAddEnglishCounter takes the English name on every Windows.
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class GpuEngines
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string source, IntPtr user, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);

    private const uint PDH_FMT_DOUBLE = 0x200, PDH_FMT_NOCAP100 = 0x8000, PDH_MORE_DATA = 0x800007D2;
    private static IntPtr query, counter;

    public static void Open()
    {
        Check(PdhOpenQueryW(null, IntPtr.Zero, out query), "PdhOpenQuery");
        Check(PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out counter), "PdhAddEnglishCounter");
        Check(PdhCollectQueryData(query), "PdhCollectQueryData");
    }

    /// <summary>Each engine's use in percent since the last call, by instance name (pid_N_..._engtype_X).</summary>
    public static Dictionary<string, double> Sample()
    {
        var values = new Dictionary<string, double>();
        if (PdhCollectQueryData(query) != 0)
            return values;
        uint size = 0, count;
        if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, IntPtr.Zero) != PDH_MORE_DATA)
            return values;
        IntPtr items = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, items) != 0)
                return values;
            // PDH_FMT_COUNTERVALUE_ITEM_W, 24 bytes: the name, then CStatus at 8 and the value at 16
            for (int i = 0; i < count; i++)
            {
                IntPtr item = items + i * 24;
                uint status = (uint)Marshal.ReadInt32(item, 8);
                if (status > 1) // PDH_CSTATUS_VALID_DATA, PDH_CSTATUS_NEW_DATA
                    continue;
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
                double had;
                values[name] = values.TryGetValue(name, out had) ? had + value : value;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(items);
        }

        return values;
    }

    private static void Check(uint status, string what)
    {
        if (status != 0)
            throw new InvalidOperationException(what + " failed: 0x" + status.ToString("x8"));
    }
}
'@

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

$invariant = [cultureinfo]::InvariantCulture
[GpuEngines]::Open()
'time,cpu_game,cpu_webview,cpu_dwm,gpu_game,gpu_webview,gpu_dwm' | Set-Content -Path $Out -Encoding utf8
$end = (Get-Date).AddSeconds($Seconds)
$last = $null
$samples = 0
while ((Get-Date) -lt $end -and -not $game.HasExited) {
    # the browser's processes can change (a page reloads), so they are looked up again every 30 samples
    if ($samples++ % 30 -eq 0) {
        $web = Get-Descendants $game.Id
        $webSet = [System.Collections.Generic.HashSet[int]]::new($web)
    }
    Start-Sleep -Milliseconds 1000
    $gpu = @{ game = 0.0; web = 0.0; dwm = 0.0 }
    foreach ($engine in [GpuEngines]::Sample().GetEnumerator()) {
        if ($engine.Key -notmatch '^pid_(\d+)_') { continue }
        $id = [int]$Matches[1]
        if ($id -eq $game.Id) { $gpu.game += $engine.Value }
        elseif ($id -eq $dwm) { $gpu.dwm += $engine.Value }
        elseif ($webSet.Contains($id)) { $gpu.web += $engine.Value }
    }
    $now = [pscustomobject]@{ at = Get-Date; game = Get-CpuMs @($game.Id); web = Get-CpuMs $web; dwm = Get-CpuMs @($dwm) }
    if ($last) {
        $span = ($now.at - $last.at).TotalSeconds
        $line = [string]::Format($invariant, '{0:HH:mm:ss.fff},{1:0},{2:0},{3:0},{4:0.0},{5:0.0},{6:0.0}', $now.at,
            (($now.game - $last.game) / $span), (($now.web - $last.web) / $span), (($now.dwm - $last.dwm) / $span),
            $gpu.game, $gpu.web, $gpu.dwm)
        Add-Content -Path $Out -Value $line
    }
    $last = $now
}
