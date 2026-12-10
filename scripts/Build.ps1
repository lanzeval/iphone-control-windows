param([switch]$Restore, [string]$OutputDirectory = 'output/IPhoneControl',
    [switch]$IncludeAirPlay, [string]$AirPlayRuntimeDirectory = '.tools/airplay/runtime',
    [switch]$IncludeAirPlayPython, [string]$AirPlayPythonDirectory = '.tools/customer-runtime/runtime')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $projectRoot
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools\dotnet-home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.tools\nuget'
$dotnetExe = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnetExe)) { $dotnetExe = (Get-Command dotnet -ErrorAction Stop).Source }
$appProjects = @('src/IPhoneControl.App/IPhoneControl.App.csproj', 'src/IPhoneControl.AgentCli/IPhoneControl.AgentCli.csproj')
$testProjects = @('tests/IPhoneControl.SelfTest/IPhoneControl.SelfTest.csproj', 'tests/IPhoneControl.AgentTests/IPhoneControl.AgentTests.csproj', 'tests/IPhoneControl.McpTests/IPhoneControl.McpTests.csproj', 'tests/IPhoneControl.TransportTests/IPhoneControl.TransportTests.csproj', 'tests/IPhoneControl.FrameTests/IPhoneControl.FrameTests.csproj', 'tests/IPhoneControl.SetupTests/IPhoneControl.SetupTests.csproj', 'tests/IPhoneControl.LayoutTests/IPhoneControl.LayoutTests.csproj')
if ($Restore) {
    foreach ($project in $appProjects) {
        & $dotnetExe restore $project --runtime win-x64 --disable-build-servers -m:1
        if ($LASTEXITCODE -ne 0) { throw 'Dependency restore failed.' }
    }
    foreach ($project in $testProjects) {
        & $dotnetExe restore $project --disable-build-servers -m:1
        if ($LASTEXITCODE -ne 0) { throw 'Test dependency restore failed.' }
    }
}
foreach ($project in $testProjects) {
    & $dotnetExe build $project -c Release --no-restore --disable-build-servers -m:1
    if ($LASTEXITCODE -ne 0) { throw 'Building self-tests failed.' }
    & $dotnetExe run --project $project -c Release --no-build --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Self-tests failed.' }
}
& (Join-Path $projectRoot 'tests/PackagingTests/Test-PackagePolicies.ps1') | Out-Null
& (Join-Path $projectRoot 'tests/PackagingTests/Test-CompanionSources.ps1') | Out-Null
& (Join-Path $projectRoot 'tests/PackagingTests/Test-NativeSourcePrivacy.ps1') | Out-Null
& (Join-Path $projectRoot 'tests/PackagingTests/Test-ArchiveMetadata.ps1') | Out-Null
if ($IncludeAirPlayPython) {
    & (Join-Path $projectRoot 'tests/RuntimePackagingTests/Test-PythonRuntimePackage.ps1') -RuntimeDirectory $AirPlayPythonDirectory -PackageChecksOnly | Out-Null
}
foreach ($project in $appProjects) {
    & $dotnetExe publish $project -c Release -r win-x64 --self-contained true --no-restore --disable-build-servers -m:1 -o $OutputDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Publishing failed. Close the app before rebuilding.' }
}
Copy-Item -LiteralPath '.\README.md' -Destination (Join-Path $OutputDirectory 'README.md') -Force
Copy-Item -LiteralPath '.\src\IPhoneControl.Core\THIRD-PARTY-NOTICES.md' -Destination (Join-Path $OutputDirectory 'THIRD-PARTY-NOTICES.md') -Force
if (Test-Path -LiteralPath '.\LICENSE') { Copy-Item -LiteralPath '.\LICENSE' -Destination (Join-Path $OutputDirectory 'LICENSE') -Force }
if (Test-Path -LiteralPath '.\docs') {
    # Historical sales drafts stay local; the public download uses the current
    # free-release and setup documentation. Do not copy the whole docs tree.
    foreach ($document in Get-ChildItem -LiteralPath '.\docs' -File -Recurse) {
        $relative = [IO.Path]::GetRelativePath((Join-Path $projectRoot 'docs'), $document.FullName).Replace('\', '/')
        if ($relative -eq 'commercial-readiness.md' -or $relative.StartsWith('sale-ready/', [StringComparison]::OrdinalIgnoreCase)) { continue }
        $destination = Join-Path $OutputDirectory ('docs/' + $relative)
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        Copy-Item -LiteralPath $document.FullName -Destination $destination -Force
    }
}
if (Test-Path -LiteralPath 'scripts/Setup-Mirroring.ps1') { Copy-Item -LiteralPath 'scripts/Setup-Mirroring.ps1' -Destination (Join-Path $OutputDirectory 'Setup-Mirroring.ps1') -Force }
$licenseDirectory = Join-Path $OutputDirectory 'runtime-licenses'
New-Item -ItemType Directory -Path $licenseDirectory -Force | Out-Null
$sdkRoots = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
[void]$sdkRoots.Add((Split-Path -Parent $dotnetExe))
$installedSdks = @(& $dotnetExe --list-sdks)
if ($LASTEXITCODE -ne 0) { throw 'Could not locate the SDK installation for runtime notices.' }
foreach ($sdk in $installedSdks) {
    if ($sdk -match '^\S+\s+\[(.+)\]\s*$') { [void]$sdkRoots.Add((Split-Path -Parent $Matches[1])) }
}
$sdkDirectory = $sdkRoots | Where-Object {
    (Test-Path -LiteralPath (Join-Path $_ 'LICENSE.txt') -PathType Leaf) -and
    (Test-Path -LiteralPath (Join-Path $_ 'ThirdPartyNotices.txt') -PathType Leaf)
} | Select-Object -First 1
if (-not $sdkDirectory) { throw 'The SDK license and third-party notices could not be located.' }

$packageRoots = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
[void]$packageRoots.Add($env:NUGET_PACKAGES)
$appAssets = Get-Content -LiteralPath 'src/IPhoneControl.App/obj/project.assets.json' -Raw | ConvertFrom-Json
foreach ($folder in $appAssets.packageFolders.PSObject.Properties) { [void]$packageRoots.Add($folder.Name) }
$publishedDependencies = Get-Content -LiteralPath (Join-Path $OutputDirectory 'IPhoneControl.deps.json') -Raw | ConvertFrom-Json
$publishedTarget = $publishedDependencies.targets.PSObject.Properties[$publishedDependencies.runtimeTarget.name]
if ($null -eq $publishedTarget) { throw 'The published runtime dependency target is missing.' }

function Get-RuntimePackage([string]$Name, [string[]]$RequiredNotices) {
    # The published manifest identifies the runtime actually shipped. Restore's
    # downloadDependencies may omit packs that are already installed with the SDK.
    $prefix = 'runtimepack.' + $Name + '/'
    $entries = @($publishedTarget.Value.PSObject.Properties.Name | Where-Object { $_.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) })
    if ($entries.Count -ne 1) { throw 'Cannot resolve a unique runtime pack version from the published dependency manifest.' }
    $runtimeVersion = $entries[0].Substring($prefix.Length)
    if ($runtimeVersion -notmatch '^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$') { throw 'The published runtime pack version is invalid.' }
    $candidates = [Collections.Generic.List[string]]::new()
    foreach ($root in $packageRoots) { $candidates.Add((Join-Path $root ($Name.ToLowerInvariant() + '/' + $runtimeVersion))) }
    foreach ($root in $sdkRoots) { $candidates.Add((Join-Path $root ('packs/' + $Name + '/' + $runtimeVersion))) }
    foreach ($candidate in $candidates) {
        $missing = @($RequiredNotices | Where-Object { -not (Test-Path -LiteralPath (Join-Path $candidate $_) -PathType Leaf) })
        if ($missing.Count -eq 0) { return $candidate }
    }
    throw 'Exact-version runtime notices were not found in restored NuGet packages or installed SDK packs.'
}
$netcorePackage = Get-RuntimePackage 'Microsoft.NETCore.App.Runtime.win-x64' @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')
$desktopPackage = Get-RuntimePackage 'Microsoft.WindowsDesktop.App.Runtime.win-x64' @('LICENSE')
$licenses = @{
    'dotnet-LICENSE.txt' = Join-Path $sdkDirectory 'LICENSE.txt'
    'dotnet-ThirdPartyNotices.txt' = Join-Path $sdkDirectory 'ThirdPartyNotices.txt'
    'netcore-LICENSE.txt' = Join-Path $netcorePackage 'LICENSE.TXT'
    'netcore-THIRD-PARTY-NOTICES.txt' = Join-Path $netcorePackage 'THIRD-PARTY-NOTICES.TXT'
    'windowsdesktop-LICENSE.txt' = Join-Path $desktopPackage 'LICENSE'
    'cswinrt-LICENSE.txt' = 'docs/runtime-licenses/cswinrt-LICENSE.txt'
    'windows-sdk-LICENSE.txt' = 'docs/runtime-licenses/windows-sdk-LICENSE.txt'
}
foreach ($notice in $licenses.GetEnumerator()) {
    Copy-Item -LiteralPath $notice.Value -Destination (Join-Path $licenseDirectory $notice.Key) -Force
}
if ($IncludeAirPlay) {
    $native = & (Join-Path $PSScriptRoot 'Copy-AirPlayRuntime.ps1') -SourceDirectory $AirPlayRuntimeDirectory -DestinationDirectory (Join-Path $OutputDirectory 'airplay-runtime')
    if (-not $native.correspondingSourceComplete) { Write-Warning 'AirPlay is included for local use. Its public binary export remains blocked until the dependency source bundle is complete.' }
}
if ($IncludeAirPlayPython) {
    . (Join-Path $PSScriptRoot 'PythonRuntimePackagePolicy.ps1')
    Copy-PythonRuntimePackage -SourceDirectory $AirPlayPythonDirectory -DestinationDirectory (Join-Path $OutputDirectory 'python-runtime') | Out-Null
}
Write-Output ('Built controller and agent CLI in ' + $OutputDirectory)
