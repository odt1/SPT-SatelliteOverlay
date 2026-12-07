<#
.SYNOPSIS
    Builds the mod in Release and zips it into dist/<Name>-<Version>.zip, ready to extract into an SPT folder.

.DESCRIPTION
    The zip holds BepInEx/plugins/<Author>-<Name>/ with the dll, README, LICENSE and THIRD-PARTY notices.
    Pass -SptPath when SPT isn't in C:\Games\SPT (or set SPT_PATH, or Spt.User.props; see the README).
    Pass -WebOverlayDir to reference Anvil-WebOverlay.dll from another folder.
#>
[CmdletBinding()]
param(
    [string] $SptPath,
    [string] $WebOverlayDir
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'Client\SatelliteOverlay.Client.csproj'
$extra = @()
if ($SptPath) { $extra += "-p:SptPath=$SptPath" }
if ($WebOverlayDir) { $extra += "-p:WebOverlayDir=$WebOverlayDir" }

$stage = Join-Path $root 'bin\package'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }

dotnet build $project -c Release -nologo -v minimal @extra
if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }

$props = dotnet msbuild $project -nologo -p:Configuration=Release @extra -getProperty:ModName -getProperty:Version | ConvertFrom-Json
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$zip = Join-Path $dist ('{0}-{1}.zip' -f $props.Properties.ModName, $props.Properties.Version)
if (Test-Path $zip) { Remove-Item $zip }
# ZipFile writes '/' separators as the zip spec requires; Compress-Archive writes '\', which some extractors mangle.
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)

Write-Host "`nPackaged $zip"
Get-ChildItem $stage -Recurse -File | ForEach-Object { '  ' + $_.FullName.Substring($stage.Length + 1) }
