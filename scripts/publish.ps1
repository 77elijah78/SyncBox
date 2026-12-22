<#
.SYNOPSIS
    Builds the self-contained SyncBox release (and optionally the ZIP and the installer).

.DESCRIPTION
    Uses the SelfContained-win-x64 publish profile, so the .NET 8 desktop runtime travels
    inside SyncBox.exe and the setup has no prerequisite page and downloads nothing.
    Output lands in publish\win-x64-self-contained next to a Fonts folder (if a font was
    placed in SyncBox\Assets\Fonts).

    Run from anywhere:
        powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
        powershell -ExecutionPolicy Bypass -File scripts\publish.ps1 -Zip -Installer

.PARAMETER ReadyToRun
    Pre-compiles the assemblies for a faster first start. Adds roughly 40 MB.

.PARAMETER FolderForm
    Many files instead of one SyncBox.exe. Starts a little faster and avoids unpacking
    native DLLs to %TEMP% on locked-down machines; use it when single-file is blocked.

.PARAMETER Zip
    Also writes artifacts\SyncBox-<version>-win-x64.zip for a portable download.

.PARAMETER Installer
    Also compiles installer\SyncBox.iss into artifacts\SyncBox-<version>-setup.exe
    (needs Inno Setup 6; ISCC.exe from PATH or "Program Files (x86)\Inno Setup 6").
#>
[CmdletBinding()]
param(
    [switch]$ReadyToRun,
    [switch]$FolderForm,
    [switch]$Zip,
    [switch]$Installer
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root      = Split-Path -Parent $PSScriptRoot
$project   = Join-Path $root 'SyncBox\SyncBox.csproj'
$payload   = Join-Path $root 'publish\win-x64-self-contained'
$artifacts = Join-Path $root 'artifacts'
$exe       = Join-Path $payload 'SyncBox.exe'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'The .NET SDK is not on PATH. Install the .NET 8 SDK from https://dotnet.microsoft.com/download/dotnet/8.0'
}

# Clear the old payload so a stale SyncBox.exe can never be packed into the installer.
if (Test-Path $payload) {
    Remove-Item -Recurse -Force $payload
}

$publishArgs = @(
    'publish', $project,
    '-c', 'Release',
    '-p:PublishProfile=SelfContained-win-x64'
)
if ($ReadyToRun) { $publishArgs += '-p:PublishReadyToRun=true' }
if ($FolderForm) { $publishArgs += '-p:PublishSingleFile=false' }

Write-Host 'Publishing SyncBox (self-contained, win-x64)...'
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}
if (-not (Test-Path $exe)) {
    throw "Publish finished but $exe is missing - check the profile name in SyncBox\Properties\PublishProfiles."
}

$published = @(Get-ChildItem $payload -Recurse -File)
$sizeMb = [math]::Round((($published | Measure-Object -Property Length -Sum).Sum / 1MB), 1)
Write-Host ('Payload: {0}  ({1} MB, {2} files)' -f $payload, $sizeMb, $published.Count)
Write-Host 'Note: the single-file build unpacks native DLLs to %TEMP%\.net on first start.'

$version = (Get-Item $exe).VersionInfo.ProductVersion
if ($version) { $version = ($version -split '\+')[0] } else { $version = '0.0.0' }

if ($Zip) {
    if (-not (Test-Path $artifacts)) {
        New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
    }
    $zipPath = Join-Path $artifacts ('SyncBox-{0}-win-x64.zip' -f $version)
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    Compress-Archive -Path (Join-Path $payload '*') -DestinationPath $zipPath
    Write-Host ('ZIP: {0}' -f $zipPath)
}

if ($Installer) {
    $iss = Join-Path $root 'installer\SyncBox.iss'
    if (-not (Test-Path $iss)) { throw "Missing installer script: $iss" }

    # The installer names its output after #define AppVersion; keep it equal to the project.
    $projectVersion = [regex]::Match((Get-Content $project -Raw), '<Version>\s*([^<\s]+)\s*</Version>').Groups[1].Value
    $issVersion = [regex]::Match((Get-Content $iss -Raw), '#define\s+AppVersion\s+"([^"]+)"').Groups[1].Value
    if ($projectVersion -and $issVersion -and $projectVersion -ne $issVersion) {
        throw "installer\SyncBox.iss says AppVersion $issVersion but SyncBox.csproj says $projectVersion - update the #define."
    }

    $iscc = $null
    $onPath = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($onPath) { $iscc = $onPath.Source }
    if (-not $iscc) {
        $bases = @(${env:ProgramFiles(x86)}, $env:ProgramFiles)
        foreach ($base in $bases) {
            if (-not $base) { continue }
            $candidate = Join-Path $base 'Inno Setup 6\ISCC.exe'
            if (Test-Path $candidate) { $iscc = $candidate; break }
        }
    }
    if (-not $iscc) {
        throw 'Inno Setup 6 was not found. Install it from https://jrsoftware.org/isdl.php, or pack the payload folder by hand.'
    }

    Write-Host ('Compiling installer with {0}...' -f $iscc)
    & $iscc $iss
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC failed with exit code $LASTEXITCODE."
    }
    $setup = Get-ChildItem $artifacts -Filter 'SyncBox-*-setup.exe' |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
    if ($setup) { Write-Host ('Installer: {0}' -f $setup.FullName) }
}
