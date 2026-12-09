<#
.SYNOPSIS
    Builds a Carrier for Windows release with Velopack (docs/UPDATES.md).

.DESCRIPTION
    Publishes the app self-contained for one architecture and packs it with `vpk pack`. The output
    folder gets the installer (CarrierMessenger-win-<arch>-Setup.exe), a portable zip, the full
    and delta .nupkg packages, and releases.win-<arch>.json, the feed the installed app reads.

    Run it once per architecture into the same output folder. To publish, upload that folder to a
    GitHub release with `vpk upload github` (the release workflow does both).

.EXAMPLE
    ./pack.ps1 -Version 0.2.0-beta.1 -Arch x64
#>
param(
    [Parameter(Mandatory)] [string] $Version,
    [ValidateSet('x64', 'arm64')] [string] $Arch = 'x64',
    [string] $Output = (Join-Path $PSScriptRoot '..\artifacts\releases'),
    [string] $ReleaseNotes
)

$ErrorActionPreference = 'Stop'
$app = Join-Path $PSScriptRoot '..\src\Carrier.App'
$publish = Join-Path $PSScriptRoot "..\artifacts\publish\win-$Arch"
$platform = if ($Arch -eq 'arm64') { 'ARM64' } else { 'x64' }

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

dotnet publish $app -c Release -r "win-$Arch" -p:Platform=$platform -p:Version=$Version --self-contained -o $publish
if ($LASTEXITCODE) { throw "dotnet publish failed ($LASTEXITCODE)" }

# The pack id is not "Carrier": Velopack installs to %LOCALAPPDATA%\<packId> and deletes that
# folder on uninstall, while the user's keys and chats live in %LOCALAPPDATA%\Carrier.
$pack = @(
    'pack',
    '--packId', 'CarrierMessenger',
    '--packVersion', $Version,
    '--packDir', $publish,
    '--packTitle', 'Carrier',
    '--packAuthors', 'Carrier contributors',
    '--mainExe', 'Carrier.exe',
    '--icon', (Join-Path $app 'Assets\Carrier.ico'),
    '--channel', "win-$Arch",
    '--runtime', "win-$Arch",
    '--outputDir', $Output
)
if ($ReleaseNotes) { $pack += @('--releaseNotes', $ReleaseNotes) }

vpk @pack
if ($LASTEXITCODE) { throw "vpk pack failed ($LASTEXITCODE)" }
