<#
.SYNOPSIS
    Builds the classic per-user setup (Inno Setup) for people who do not use the Microsoft Store.

.DESCRIPTION
    Publishes the app self-contained (the same step as build-msix.ps1, see common.ps1) and compiles
    packaging/installer/WorkTrace.iss into .artifacts/installer/WorkTrace-Setup-<version>-<arch>.exe.
    The Inno Setup compiler comes from the NuGet package Tools.InnoSetup, restored into .artifacts/tools, unless
    -IsccPath points at another ISCC.exe (for example the copy preinstalled on a CI runner).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File packaging/build-installer.ps1
#>
[CmdletBinding()]
param(
    # major.minor.patch; defaults to the latest release tag (see Get-ProductVersion in common.ps1).
    [string]$Version,
    [ValidateSet('x64', 'arm64')]
    [string]$Architecture = 'x64',
    # Optional ISCC.exe to use instead of the NuGet copy.
    [string]$IsccPath
)

. (Join-Path $PSScriptRoot 'common.ps1')

if (-not $Version) { $Version = Get-ProductVersion }
if (-not ($Version -match '^\d+\.\d+\.\d+$')) { throw "Version '$Version' must be major.minor.patch." }

if (-not $IsccPath) {
    Write-Host "Restoring packaging tools..."
    $tools = Restore-PackagingTools
    $IsccPath = Join-Path $tools.InnoSetup 'tools\ISCC.exe'
}
if (-not (Test-Path $IsccPath)) { throw "ISCC.exe not found at $IsccPath; pass -IsccPath." }

Write-Host "Publishing self-contained win-$Architecture..."
$publish = Publish-WorkTrace -Architecture $Architecture -Version $Version

$outDir = Join-Path $script:Artifacts 'installer'
New-Item -ItemType Directory -Force $outDir | Out-Null
$output = Join-Path $outDir "WorkTrace-Setup-$Version-$Architecture.exe"
if (Test-Path $output) { Remove-Item $output -Force }

Write-Host "Compiling the installer..."
Invoke-Native $IsccPath @(
    '/Q',
    "/DAppVersion=$Version",
    "/DArch=$Architecture",
    "/DSourceDir=$publish",
    "/DOutputDir=$outDir",
    (Join-Path $PSScriptRoot 'installer\WorkTrace.iss')
) (Join-Path $outDir 'iscc.log')

if (-not (Test-Path $output)) { throw "ISCC finished but $output is missing." }
Write-Host "Installer: $output ($(Format-Size (Get-Item $output).Length))"
