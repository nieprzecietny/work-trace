<#
.SYNOPSIS
    Builds the WorkTrace MSIX package (Microsoft Store or sideloading) with the .NET SDK and NuGet only.

.DESCRIPTION
    1. Restores makeappx/makepri/signtool (NuGet Microsoft.Windows.SDK.BuildTools) into .artifacts/tools.
    2. Publishes the app self-contained for win-<Architecture> and verifies blazor.web.js and the GUI subsystem.
    3. Stages the publish output, the filled AppxManifest.xml and the logo assets under .artifacts/msix/.
    4. Builds resources.pri (makepri) and packs .artifacts/msix/WorkTrace_<version>_<arch>.msix (makeappx validates
       the manifest against the schema while packing).
    5. Signs it only when -CertificatePath is given. The Store takes the unsigned package and signs it itself.

    Identity values for the Store come from Partner Center -> the app -> Product management -> Product identity.
    See docs/packaging.md.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File packaging/build-msix.ps1
#>
[CmdletBinding()]
param(
    # Package/Identity/Name (Partner Center: "Package/Identity/Name").
    [string]$IdentityName = 'WorkTrace.Dev',
    # Package/Identity/Publisher (Partner Center: "Package/Identity/Publisher", e.g. CN=XXXXXXXX-XXXX-...).
    [string]$Publisher = 'CN=WorkTrace Dev',
    # Package/Properties/PublisherDisplayName (Partner Center: "Package/Properties/PublisherDisplayName").
    [string]$PublisherDisplayName = 'WorkTrace Dev',
    # Shown name; for the Store it must be a name reserved for the app in Partner Center.
    [string]$DisplayName = 'WorkTrace',
    # major.minor.patch (defaults to the latest release tag, see Get-ProductVersion in common.ps1) or a full
    # four-part version.
    [string]$Version,
    [ValidateSet('x64', 'arm64')]
    [string]$Architecture = 'x64',
    # Optional .pfx for a sideload build; its subject must equal -Publisher.
    [string]$CertificatePath,
    [string]$CertificatePassword
)

. (Join-Path $PSScriptRoot 'common.ps1')

if (-not $Version) { $Version = Get-ProductVersion }
$parts = $Version.Split('.')
if ($parts.Count -eq 3) { $Version = "$Version.0" } elseif ($parts.Count -ne 4) { throw "Version '$Version' must have 3 or 4 parts." }
if (-not ($Version -match '^\d+\.\d+\.\d+\.0$')) { throw "MSIX version '$Version' must be numeric and end in .0 (the Store reserves the fourth part)." }
if (-not ($IdentityName -match '^[A-Za-z0-9.\-]{3,50}$')) { throw "IdentityName '$IdentityName' must be 3-50 characters of A-Z, a-z, 0-9, '.' and '-'." }
if (-not $Publisher.StartsWith('CN=')) { throw "Publisher '$Publisher' must be a distinguished name starting with CN=." }

$msixRoot = Join-Path $script:Artifacts 'msix'
$staging = Join-Path $msixRoot "staging-$Architecture"
$priRoot = Join-Path $msixRoot "pri-$Architecture"
$output = Join-Path $msixRoot "WorkTrace_${Version}_$Architecture.msix"
New-Item -ItemType Directory -Force $msixRoot | Out-Null

Write-Host "Restoring packaging tools..."
$tools = Restore-PackagingTools
$makeappx = Find-SdkTool $tools.SdkBuildTools 'makeappx.exe'
$makepri = Find-SdkTool $tools.SdkBuildTools 'makepri.exe'

Write-Host "Publishing self-contained win-$Architecture..."
$publish = Publish-WorkTrace -Architecture $Architecture -Version $Version

Write-Host "Staging package content..."
foreach ($dir in $staging, $priRoot) {
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    New-Item -ItemType Directory -Force $dir | Out-Null
}
Copy-Item (Join-Path $publish '*') $staging -Recurse

$values = @{
    IdentityName = $IdentityName
    Publisher = $Publisher
    PublisherDisplayName = $PublisherDisplayName
    DisplayName = $DisplayName
    Version = $Version
    Architecture = $Architecture
}
$manifest = Get-Content (Join-Path $PSScriptRoot 'msix\AppxManifest.xml') -Raw -Encoding UTF8
foreach ($key in $values.Keys) {
    $manifest = $manifest.Replace("{{$key}}", [System.Security.SecurityElement]::Escape($values[$key]))
}
if ($manifest -match '\{\{\w+\}\}') { throw "Unfilled placeholder $($Matches[0]) in AppxManifest.xml." }
$utf8 = New-Object System.Text.UTF8Encoding($false)
foreach ($dir in $staging, $priRoot) {
    [System.IO.File]::WriteAllText((Join-Path $dir 'AppxManifest.xml'), $manifest, $utf8)
    Copy-Item (Join-Path $PSScriptRoot 'msix\Assets') (Join-Path $dir 'Assets') -Recurse
}

# resources.pri indexes only the manifest and the logos (a separate root, so the app's files are not indexed).
Write-Host "Building resources.pri..."
$priConfig = Join-Path $msixRoot 'priconfig.xml'
Invoke-Native $makepri @('createconfig', '/cf', $priConfig, '/dq', 'pl-PL', '/pv', '10.0.0', '/o') (Join-Path $msixRoot 'makepri-config.log')
[xml]$config = Get-Content $priConfig -Raw
$packaging = $config.SelectSingleNode('/resources/packaging')
if ($null -ne $packaging) { [void]$packaging.ParentNode.RemoveChild($packaging) }  # one package, no resource packs
$config.Save($priConfig)
Invoke-Native $makepri @('new', '/pr', $priRoot, '/cf', $priConfig, '/mn', (Join-Path $priRoot 'AppxManifest.xml'),
    '/of', (Join-Path $staging 'resources.pri'), '/o') (Join-Path $msixRoot 'makepri.log')

Write-Host "Packing..."
if (Test-Path $output) { Remove-Item $output -Force }
Invoke-Native $makeappx @('pack', '/d', $staging, '/p', $output, '/o') (Join-Path $msixRoot 'makeappx.log')

if ($CertificatePath) {
    Write-Host "Signing with the given certificate..."
    $signtool = Find-SdkTool $tools.SdkBuildTools 'signtool.exe'
    $signArgs = @('sign', '/fd', 'SHA256', '/f', (Resolve-Path $CertificatePath).Path)
    if ($CertificatePassword) { $signArgs += @('/p', $CertificatePassword) }
    $signArgs += $output
    Invoke-Native $signtool $signArgs (Join-Path $msixRoot 'signtool.log')
}

$size = (Get-Item $output).Length
$state = if ($CertificatePath) { 'signed' } else { 'unsigned (Store submission)' }
Write-Host "MSIX: $output ($(Format-Size $size), $state)"
