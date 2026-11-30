<#
.SYNOPSIS
    Runs SatelliteOverlay's browser checks: Satellite's page with the mod's adapters, through the mod's own proxy, in
    headless Edge. No game and no SPT server needed.

.DESCRIPTION
    Builds the test host (host/), which serves a Satellite web folder as a stand-in SPT server and runs the mod's proxy
    (Client/Proxy/SatelliteProxy.cs) in front of it with the adapters read straight from Client/Web. Then runs
    checks.js in headless Edge and stops the host again. The first run installs puppeteer-core into node_modules.

    The Satellite page comes from the Satellite installed in the SPT the mod builds against (SptPath, see
    Directory.Build.props), or from -SatelliteWeb: after a Satellite update, point it at the new version's web folder.
    Nothing of Satellite's is copied into the repository.

.EXAMPLE
    pwsh tests/web/run.ps1
.EXAMPLE
    pwsh tests/web/run.ps1 -SatelliteWeb D:\satellite-1.2\web flyout
    Only the checks whose name contains "flyout", against another Satellite.
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [string] $SatelliteWeb,
    [string] $SptPath,
    [string] $Edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe',
    # parts of check names: only those checks run
    [Parameter(ValueFromRemainingArguments)] [string[]] $Only = @()
)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$root = Resolve-Path (Join-Path $here '..\..')

if (-not $SatelliteWeb) {
    $extra = @()
    if ($SptPath) { $extra += "-p:SptPath=$SptPath" }
    $spt = (dotnet msbuild (Join-Path $root 'Client\SatelliteOverlay.Client.csproj') -nologo @extra -getProperty:SptRoot).Trim()
    $SatelliteWeb = Join-Path $spt 'SPT_Runtime\user\mods\Satellite\web'
}
if (-not (Test-Path (Join-Path $SatelliteWeb 'index.html'))) {
    throw "No Satellite page in $SatelliteWeb. Pass -SatelliteWeb <Satellite's web folder> (or -SptPath)."
}
if (-not (Test-Path $Edge)) { throw "Edge is not at $Edge; pass -Edge <msedge.exe>." }

if (-not (Test-Path (Join-Path $here 'node_modules\puppeteer-core'))) {
    Write-Host 'Installing puppeteer-core...'
    $env:PUPPETEER_SKIP_DOWNLOAD = '1'
    Push-Location $here
    try { npm ci --no-audit --no-fund --loglevel=error } finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw 'npm ci failed.' }
}

$built = dotnet build (Join-Path $here 'host') -c Release -nologo -v quiet 2>&1
if ($LASTEXITCODE -ne 0) { $built; throw 'The test host did not build.' }

$log = Join-Path ([IO.Path]::GetTempPath()) "satelliteoverlay-webtest-$PID.log"
# the flyout's Downloads folder for the checks: the files Export saves and Import lists
$downloads = Join-Path ([IO.Path]::GetTempPath()) "satelliteoverlay-webtest-$PID-downloads"
$start = [Diagnostics.ProcessStartInfo]::new('dotnet')
foreach ($arg in @((Join-Path $here 'host\bin\Release\net10.0\WebTestHost.dll'), $SatelliteWeb, (Join-Path $root 'Client\Web'), $log, $downloads)) {
    $start.ArgumentList.Add($arg)
}
$start.UseShellExecute = $false
$start.RedirectStandardInput = $true
$start.RedirectStandardOutput = $true
# Only this process is stopped afterwards, by its handle: nothing else is matched by name.
$server = [Diagnostics.Process]::Start($start)
$code = 1
try {
    $origin = $null
    $dead = $null
    $files = $null
    while (-not ($origin -and $dead -and $files)) {
        $line = $server.StandardOutput.ReadLine()
        if ($null -eq $line) { throw 'The test host stopped before it was ready.' }
        if ($line.StartsWith('ORIGIN ')) { $origin = $line.Substring(7) }
        elseif ($line.StartsWith('DEAD ')) { $dead = $line.Substring(5) }
        elseif ($line.StartsWith('FILES ')) { $files = $line.Substring(6) }
    }
    Write-Host "Satellite's page from $SatelliteWeb, through the proxy at $origin`n"
    Push-Location $here
    try { node checks.js $origin $dead $files $downloads $Edge @Only } finally { Pop-Location }
    $code = $LASTEXITCODE
}
finally {
    # its input closed, the host stops by itself
    $server.StandardInput.Close()
    if (-not $server.WaitForExit(5000)) { $server.Kill() }
    if (Test-Path $log) {
        $warnings = @(Get-Content $log | Where-Object { $_.StartsWith('WARN ') -and $_ -notlike 'WARN dead: *' })
        if ($warnings) { Write-Host "`nThe proxy warned:"; $warnings | ForEach-Object { "  $_" } }
        Remove-Item $log
    }
    if (Test-Path $downloads) { Remove-Item $downloads -Recurse }
}
exit $code
