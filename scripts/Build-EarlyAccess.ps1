#requires -Version 7.0
[CmdletBinding()]
param(
    [switch]$Restore,
    [string]$Python = 'python',
    [string]$NativeRuntimeDirectory = '.tools/airplay/runtime',
    [string]$MsysDirectory = '.tools/airplay/msys64',
    [string]$PythonRuntimeDirectory = '.tools/customer-runtime/runtime',
    [string[]]$ExtraForbiddenValues = @(),
    [switch]$StableAssetNames
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$project = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
Set-Location -LiteralPath $project
. (Join-Path $PSScriptRoot 'AirPlayPackagePolicy.ps1')
. (Join-Path $PSScriptRoot 'PythonRuntimePackagePolicy.ps1')
. (Join-Path $PSScriptRoot 'NativeSourcePrivacyPolicy.ps1')
$version = [string]([xml](Get-Content -LiteralPath 'Directory.Build.props' -Raw)).Project.PropertyGroup[0].Version
if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid shared product version.' }
$native = Get-AirPlayPackageInventory $NativeRuntimeDirectory -RequireCorrespondingSource
Get-PythonRuntimePackageInventory $PythonRuntimeDirectory | Out-Null
# This step is offline: it rechecks signatures against the existing build
# keyring, exact cached binary recipes, source archive members and Rust locks.
& $Python -B native/airplay/stage_sources.py --verify-staged $native.Root --msys ([IO.Path]::GetFullPath($MsysDirectory))
if ($LASTEXITCODE -ne 0) { throw 'Offline corresponding-source verification failed. No customer build was exported.' }
$reportDigest = (Get-FileHash -LiteralPath (Join-Path $native.Root 'sources/source-acquisition.json') -Algorithm SHA256).Hash.ToLowerInvariant()
Get-ReviewedNativeArchiveHashes -RuntimeDirectory $native.Root -Inventory $native -UpstreamMetadataPath native/airplay/upstream.json -AcquisitionReviewSha256 $reportDigest | Out-Null
$stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssZ') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8)
$publish = Join-Path $project ('output/early-access-' + $stamp)
if (Test-Path -LiteralPath $publish) { throw 'Use a fresh output directory.' }
& (Join-Path $PSScriptRoot 'Build.ps1') -Restore:$Restore -OutputDirectory $publish -IncludeAirPlay -AirPlayRuntimeDirectory $native.Root -IncludeAirPlayPython -AirPlayPythonDirectory $PythonRuntimeDirectory
if ($LASTEXITCODE -ne 0) { throw 'Early-access build failed.' }
$source = & (Join-Path $PSScriptRoot 'Export-Public.ps1') -Version $version -ExtraForbiddenValues $ExtraForbiddenValues -StableAssetNames:$StableAssetNames
$binary = & (Join-Path $PSScriptRoot 'Export-Binary.ps1') -PublishDirectory $publish -Version $version -NativeSourceReviewSha256 $reportDigest -ExtraForbiddenValues $ExtraForbiddenValues -StableAssetNames:$StableAssetNames
if (-not $binary.airPlayIncluded -or -not $binary.airPlayPythonIncluded -or -not $binary.nativeSourceZip) { throw 'The early-access product is missing a required runtime or source companion.' }
[ordered]@{
    version = $version
    windowsZip = $binary.releaseZip
    windowsSha256 = $binary.zipSha256
    applicationSourceZip = $source.sourceZip
    applicationSourceSha256 = $source.zipSha256
    nativeSourceZip = $binary.nativeSourceZip
    nativeSourceSha256 = $binary.nativeSourceSha256
    privacyChecksPassed = $source.privacyCheckPassed -and $binary.privacyCheckPassed
    published = $false
    limitation = 'Local packaging checks do not prove clean-machine or broad device compatibility. Distribute all three matching downloads and retain the licenses.'
} | ConvertTo-Json -Depth 4
