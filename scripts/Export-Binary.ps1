#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDirectory,
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')][string]$Version = '0.6.0-beta.1',
    [string[]]$ExtraForbiddenValues = @(),
    [string]$NativeSourceReviewSha256,
    [switch]$CheckOnly,
    [switch]$StableAssetNames
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'AirPlayPackagePolicy.ps1')
. (Join-Path $PSScriptRoot 'CompanionSourcePackage.ps1')
. (Join-Path $PSScriptRoot 'PythonRuntimePackagePolicy.ps1')
. (Join-Path $PSScriptRoot 'NativeSourcePrivacyPolicy.ps1')
. (Join-Path $PSScriptRoot 'ZipMetadataPolicy.ps1')
$projectRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$publishRoot = [IO.Path]::GetFullPath($PublishDirectory)
$location = Get-PublicArchiveLocation -ArtifactDirectory (Join-Path $projectRoot 'artifacts') -Version $Version -Kind win-x64 -StableAssetNames:$StableAssetNames
$artifactRoot = $location.ArtifactRoot
$stamp = $location.Stamp
$baseName = $location.BaseName
$stagingRoot = Join-Path $artifactRoot ('.binary-staging-' + $stamp)
$finalRoot = Join-Path $artifactRoot $baseName
$zipTemp = Join-Path $artifactRoot ('.binary-staging-' + $stamp + '.zip')
$zipPath = Join-Path $artifactRoot ($baseName + '.zip')
$checksumPath = Join-Path $artifactRoot ($baseName + '.sha256')
$sourceZipTemp = Join-Path $artifactRoot ('.native-sources-' + $stamp + '.zip')
$sourceZipPath = Join-Path $artifactRoot ($baseName + '-native-sources.zip')
$sourceChecksumPath = Join-Path $artifactRoot ($baseName + '-native-sources.sha256')
$locales = @('cs', 'de', 'es', 'fr', 'it', 'ja', 'ko', 'pl', 'pt-BR', 'ru', 'tr', 'zh-Hans', 'zh-Hant')
$appFiles = @('IPhoneControl.exe', 'IPhoneControl.dll', 'IPhoneControl.Core.dll', 'IPhoneControl.AgentProtocol.dll', 'iphone-control-agent.exe', 'iphone-control-agent.dll')
$configFiles = @('IPhoneControl.deps.json', 'IPhoneControl.runtimeconfig.json', 'iphone-control-agent.deps.json', 'iphone-control-agent.runtimeconfig.json')
$documentationFiles = @('README.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md')
$mirroringFiles = @('receiver.py', 'airplay_receiver.py', 'prepare_support.py', 'requirements.txt', 'COPYING', 'NOTICE.md')
$runtimeFiles = @('Accessibility.dll', 'clretwrc.dll', 'clrgc.dll', 'clrjit.dll', 'coreclr.dll', 'createdump.exe', 'D3DCompiler_47_cor3.dll', 'DirectWriteForwarder.dll', 'hostfxr.dll', 'hostpolicy.dll', 'mscordaccore.dll', 'mscordbi.dll', 'mscorlib.dll', 'mscorrc.dll', 'msquic.dll', 'netstandard.dll', 'PenImc_cor3.dll', 'PresentationCore.dll', 'PresentationFramework.dll', 'PresentationNative_cor3.dll', 'PresentationUI.dll', 'ReachFramework.dll', 'System.dll', 'UIAutomationClient.dll', 'UIAutomationClientSideProviders.dll', 'UIAutomationProvider.dll', 'UIAutomationTypes.dll', 'vcruntime140_cor3.dll', 'WindowsBase.dll', 'WindowsFormsIntegration.dll', 'WinRT.Runtime.dll', 'wpfgfx_cor3.dll')
$resourceFiles = @('Microsoft.VisualBasic.Forms.resources.dll', 'PresentationCore.resources.dll', 'PresentationFramework.resources.dll', 'PresentationUI.resources.dll', 'ReachFramework.resources.dll', 'System.Windows.Controls.Ribbon.resources.dll', 'System.Windows.Forms.Design.resources.dll', 'System.Windows.Forms.Primitives.resources.dll', 'System.Windows.Forms.resources.dll', 'System.Windows.Input.Manipulations.resources.dll', 'System.Xaml.resources.dll', 'UIAutomationClient.resources.dll', 'UIAutomationClientSideProviders.resources.dll', 'UIAutomationProvider.resources.dll', 'UIAutomationTypes.resources.dll', 'WindowsBase.resources.dll', 'WindowsFormsIntegration.resources.dll')
$requiredLicenses = @('dotnet-LICENSE.txt', 'dotnet-ThirdPartyNotices.txt', 'netcore-LICENSE.txt', 'netcore-THIRD-PARTY-NOTICES.txt', 'windowsdesktop-LICENSE.txt', 'cswinrt-LICENSE.txt', 'windows-sdk-LICENSE.txt')
$files = [Collections.Generic.List[IO.FileInfo]]::new()
$findings = [Collections.Generic.List[object]]::new()
$reviewedUpstreamFindings = 0
$reviewedHashes = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$nativeFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$nativeDirectories = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$nativeSourceFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$nativeSourceArchives = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$nativeExpectedHashes = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$pythonFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$pythonDirectories = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$pythonExpectedHashes = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$rules = [ordered]@{
    'personal-filesystem-path' = '(?i)(?:[A-Z]:[\\/]+Users[\\/]+[^\s"''<>\\/\x00]+|/(?:Users|home)/[^\s"''<>/\x00]+)'
    'bluetooth-device-identifier' = '(?i)(?:BTH(?:LE|ENUM|LEDEVICE)?[\\#]+(?:DEV_|\{)|USB[\\#]+VID_[0-9A-F]{4})'
    'private-key-material' = '-----BEGIN (?:RSA |EC |OPENSSH |DSA )?PRIVATE KEY-----'
    'provider-token' = '(?i)\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|sk-(?:proj-)?[A-Za-z0-9_-]{20,}|AKIA[0-9A-Z]{16})\b'
}

function Assert-ArtifactPath([string]$Candidate) {
    $resolved = [IO.Path]::GetFullPath($Candidate)
    $boundary = [IO.Path]::GetFullPath($artifactRoot) + [IO.Path]::DirectorySeparatorChar
    if (-not $resolved.StartsWith($boundary, [StringComparison]::OrdinalIgnoreCase)) { throw 'A release destination is outside the artifacts directory.' }
}

function Assert-NoLink([IO.FileSystemInfo]$Entry) {
    if (($Entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Binary export does not follow filesystem links.' }
}

function Test-AllowedFile([string]$Relative) {
    if ($Relative -ieq 'docs/commercial-readiness.md' -or $Relative.StartsWith('docs/sale-ready/', [StringComparison]::OrdinalIgnoreCase)) { return $false }
    if ($nativeFiles.Contains($Relative)) { return $true }
    if ($pythonFiles.Contains($Relative)) { return $true }
    $parts = $Relative.Split('/')
    if ($parts.Count -eq 1) {
        if ($Relative -in $appFiles -or $Relative -in $configFiles -or $Relative -in $documentationFiles -or $Relative -in $runtimeFiles -or $Relative -ceq 'Setup-Mirroring.ps1') { return $true }
        return $Relative -cmatch '^(?:(?:System|Microsoft)\.[A-Za-z0-9_.-]+|PresentationFramework[.-][A-Za-z0-9_.-]+|mscordaccore_amd64_amd64_[0-9.]+)\.dll$'
    }
    if ($parts.Count -eq 2 -and $parts[0] -in $locales) { return $parts[1] -in $resourceFiles }
    if ($parts.Count -eq 2 -and $parts[0] -eq 'runtime-licenses') { return $parts[1] -in $requiredLicenses }
    if ($parts.Count -eq 2 -and $parts[0] -ceq 'mirroring') { return $parts[1] -cin $mirroringFiles }
    if ($parts[0] -eq 'docs') {
        return $Relative -cmatch '^docs/(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+\.(?:md|txt)$'
    }
    return $false
}

function Add-PublishTree([string]$Directory) {
    Assert-NoLink (Get-Item -LiteralPath $Directory)
    foreach ($entry in Get-ChildItem -LiteralPath $Directory -Force) {
        Assert-NoLink $entry
        $relative = [IO.Path]::GetRelativePath($publishRoot, $entry.FullName).Replace('\', '/')
        if ($relative -ieq 'docs/sale-ready' -or $relative.StartsWith('docs/sale-ready/', [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Private sales drafts are excluded from the free public release. Use a fresh publish folder.'
        }
        if ($entry.PSIsContainer) {
            $parts = $relative.Split('/')
            $allowedDirectory = $nativeDirectories.Contains($relative) -or $pythonDirectories.Contains($relative) -or ($parts.Count -eq 1 -and ($parts[0] -in $locales -or $parts[0] -in @('docs', 'runtime-licenses', 'mirroring'))) -or $relative -cmatch '^docs/(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+$'
            if (-not $allowedDirectory) { throw 'Publish output contains an unexpected directory. Use a fresh publish folder.' }
            Add-PublishTree $entry.FullName
        } else {
            if (-not (Test-AllowedFile $relative)) { throw 'Publish output contains a file outside the binary-release allowlist. Use a fresh publish folder without logs, symbols, or captures.' }
            $files.Add($entry)
        }
    }
}

function Test-Content([string]$Text, [Collections.Generic.HashSet[string]]$Matches) {
    foreach ($rule in $rules.GetEnumerator()) {
        if ([regex]::IsMatch($Text, $rule.Value)) { [void]$Matches.Add($rule.Key) }
    }
    if ($Text.Contains($projectRoot, [StringComparison]::OrdinalIgnoreCase)) { [void]$Matches.Add('local-build-root') }
    foreach ($value in $ExtraForbiddenValues) {
        if (-not [string]::IsNullOrWhiteSpace($value) -and $Text.Contains($value, [StringComparison]::OrdinalIgnoreCase)) {
            [void]$Matches.Add('additional-private-value')
            break
        }
    }
}

if (-not (Test-Path -LiteralPath $publishRoot -PathType Container)) { throw 'The publish directory does not exist.' }
Assert-NoLink (Get-Item -LiteralPath $publishRoot)
# Reject linked ancestors as well as leaf entries, without inspecting any linked target.
$ancestor = (Get-Item -LiteralPath $publishRoot).Parent
while ($null -ne $ancestor) { Assert-NoLink $ancestor; $ancestor = $ancestor.Parent }
$nativeRoot = Join-Path $publishRoot 'airplay-runtime'
if (Test-Path -LiteralPath $nativeRoot) {
    # Local build/use is independent of distribution readiness. Public export
    # requires complete exact-version sources/recipes for the native dependencies.
    $nativePackage = Get-AirPlayPackageInventory $nativeRoot -RequireCorrespondingSource
    $reviewedSourceArchives = Get-ReviewedNativeArchiveHashes -RuntimeDirectory $nativeRoot -Inventory $nativePackage -UpstreamMetadataPath (Join-Path $projectRoot 'native/airplay/upstream.json') -AcquisitionReviewSha256 $NativeSourceReviewSha256
    if (-not (Test-Path -LiteralPath (Join-Path $nativeRoot 'package-manifest.json') -PathType Leaf)) { throw 'Copy the reviewed AirPlay runtime using Copy-AirPlayRuntime.ps1 before exporting.' }
    foreach ($relative in $nativePackage.Files) {
        [void]$nativeFiles.Add('airplay-runtime/' + $relative)
        if ($nativePackage.Hashes.ContainsKey($relative)) { $nativeExpectedHashes.Add('airplay-runtime/' + $relative, $nativePackage.Hashes[$relative]) }
        if ($relative.StartsWith('sources/', [StringComparison]::Ordinal)) {
            [void]$nativeSourceFiles.Add('airplay-runtime/' + $relative)
            if ($reviewedSourceArchives.ContainsKey($relative)) { [void]$nativeSourceArchives.Add('airplay-runtime/' + $relative) }
            elseif ($relative -cmatch '\.(?:tar\.(?:gz|xz|zst|bz2)|zip|crate)$' -and $relative -cne 'sources/iphone-control-airplay-bridge.zip') { throw 'An upstream source archive lacks reviewed acquisition provenance. Verify native sources and supply the acquisition report SHA-256.' }
        }
        $directory = 'airplay-runtime/' + $relative
        while ($directory.Contains('/')) { $directory = $directory.Substring(0, $directory.LastIndexOf('/')); [void]$nativeDirectories.Add($directory) }
    }
}
$pythonRoot = Join-Path $publishRoot 'python-runtime'
if (Test-Path -LiteralPath $pythonRoot) {
    $pythonPackage = Get-PythonRuntimePackageInventory $pythonRoot
    foreach ($relative in $pythonPackage.Files) {
        [void]$pythonFiles.Add('python-runtime/' + $relative)
        $pythonExpectedHashes.Add('python-runtime/' + $relative, $pythonPackage.Hashes[$relative])
        $directory = 'python-runtime/' + $relative
        while ($directory.Contains('/')) { $directory = $directory.Substring(0, $directory.LastIndexOf('/')); [void]$pythonDirectories.Add($directory) }
    }
}
Add-PublishTree $publishRoot
foreach ($required in ($appFiles + $configFiles + $documentationFiles + @('docs/agent-guide.md', 'docs/privacy.md', 'docs/mirroring.md', 'Setup-Mirroring.ps1') + @($requiredLicenses | ForEach-Object { 'runtime-licenses/' + $_ }) + @($mirroringFiles | ForEach-Object { 'mirroring/' + $_ }))) {
    if (-not (Test-Path -LiteralPath (Join-Path $publishRoot $required) -PathType Leaf)) { throw 'Required application files, documentation, or runtime licenses are missing.' }
}
foreach ($name in $configFiles) {
    $configuration = Get-Content -LiteralPath (Join-Path $publishRoot $name) -Raw | ConvertFrom-Json
    $allowedProperties = if ($name.EndsWith('.deps.json')) { @('runtimeTarget', 'compilationOptions', 'targets', 'libraries', 'runtimes') } else { @('runtimeOptions') }
    if (@($configuration.PSObject.Properties.Name | Where-Object { $_ -notin $allowedProperties }).Count -gt 0) { throw 'Unexpected metadata in an application runtime configuration.' }
}
foreach ($file in $files) {
    $relative = [IO.Path]::GetRelativePath($publishRoot, $file.FullName).Replace('\', '/')
    $verifiedSourceArchive = $nativeSourceArchives.Contains($relative)
    if ($file.Length -gt $(if ($verifiedSourceArchive) { 2GB } else { 100MB })) { throw 'An unexpectedly large publish file requires manual review.' }
    $matches = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $filenameMatches = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    Test-Content $relative $filenameMatches
    $bytes = $null
    if ($verifiedSourceArchive) {
        $currentHash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    } else {
        # Scan and hash one byte snapshot so a concurrent writer cannot swap
        # different content between the hash check and the privacy inspection.
        $bytes = [IO.File]::ReadAllBytes($file.FullName)
        if ($bytes.Length -gt 100MB) { throw 'An unexpectedly large publish file requires manual review.' }
        $currentHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
    }
    if ($nativeExpectedHashes.ContainsKey($relative) -and $nativeExpectedHashes[$relative] -ine $currentHash) { throw 'A native package file changed after inventory verification.' }
    if ($pythonExpectedHashes.ContainsKey($relative) -and $pythonExpectedHashes[$relative] -ine $currentHash) { throw 'A portable Python file changed after inventory verification.' }
    if ($verifiedSourceArchive -and -not $nativeExpectedHashes.ContainsKey($relative)) { throw 'A native source archive has no verified inventory hash.' }
    $reviewedHashes.Add($relative, $currentHash)
    if (-not $verifiedSourceArchive) {
        Test-Content ([Text.Encoding]::UTF8.GetString($bytes)) $matches
        # Managed string heaps can begin on either byte alignment. Inspect both UTF-16 orders.
        foreach ($encoding in @([Text.Encoding]::Unicode, [Text.Encoding]::BigEndianUnicode)) {
            foreach ($offset in @(0, 1)) {
                if ($bytes.Length -gt $offset) { Test-Content ($encoding.GetString($bytes, $offset, $bytes.Length - $offset)) $matches }
            }
        }
        if ($relative -ceq 'airplay-runtime/sources/iphone-control-airplay-bridge.zip') {
            foreach ($sourceText in Get-LocalNativeBridgeText -Bytes $bytes) { Test-Content $sourceText $matches }
        }
    }
    foreach ($ruleName in $filenameMatches) { [void]$matches.Add($ruleName) }
    foreach ($ruleName in $matches) {
        if ($nativeExpectedHashes.ContainsKey($relative) -and (Test-ReviewedNativePrivacyMatch $relative $currentHash $ruleName)) {
            $reviewedUpstreamFindings++
            continue
        }
        $safePath = if ($filenameMatches.Count -gt 0) { '[redacted filename]' } else { $relative }
        $findings.Add([pscustomobject]@{ path = $safePath; rule = $ruleName })
    }
}
if ($findings.Count -gt 0) {
    foreach ($finding in $findings) { Write-Warning ('{0}: {1}' -f $finding.path, $finding.rule) }
    throw ('Binary privacy check failed with {0} finding(s). No matched values were printed.' -f $findings.Count)
}
if ($CheckOnly) {
    [pscustomobject]@{ version = $Version; releaseFiles = $files.Count; privacyCheckPassed = $true; airPlayIncluded = $nativeFiles.Count -gt 0; airPlayPythonIncluded = $pythonFiles.Count -gt 0; sourceArchiveFiles = $nativeSourceArchives.Count; archiveCreated = $false }
    return
}

foreach ($destination in @($stagingRoot, $finalRoot, $zipTemp, $zipPath, $checksumPath, $sourceZipTemp, $sourceZipPath, $sourceChecksumPath)) { Assert-ArtifactPath $destination }
Initialize-PublicArtifactRoot -Path $artifactRoot -RequireNew:$StableAssetNames
Assert-NoLink (Get-Item -LiteralPath $artifactRoot)
New-Item -ItemType Directory -Path $stagingRoot | Out-Null
$manifestFiles = [Collections.Generic.List[object]]::new()
$sourcePackage = $null
if ($nativeSourceFiles.Count -gt 0) {
    $sourcePackage = New-VerifiedCompanionSourceZip -SourceRoot $publishRoot -RelativePaths @($nativeSourceFiles | Sort-Object) -ReviewedHashes $reviewedHashes -DestinationZip $sourceZipTemp -Version $Version
    $sourceNotice = @"
# Native corresponding sources

This Windows package has a matching source download:

File: $([IO.Path]::GetFileName($sourceZipPath))
SHA-256: $($sourcePackage.sha256)

Publishers: provide that archive alongside this Windows download at no extra
charge, together with the original application/helper source ZIP and license
notices. Do not publish this Windows archive by itself.

Customers: the source archive is optional for running the app. Extract it into
this folder to restore airplay-runtime/sources and the complete native package
inventory. Read READ-SOURCES.md and the included recipes to rebuild or modify it.
"@
    $noticePath = Join-Path $stagingRoot 'NATIVE-SOURCES.md'
    [IO.File]::WriteAllText($noticePath, $sourceNotice, [Text.UTF8Encoding]::new($false))
    $manifestFiles.Add([pscustomobject]@{ path = 'NATIVE-SOURCES.md'; bytes = (Get-Item -LiteralPath $noticePath).Length; sha256 = (Get-FileHash -LiteralPath $noticePath -Algorithm SHA256).Hash.ToLowerInvariant() })
}
foreach ($file in $files | Sort-Object FullName) {
    $relative = [IO.Path]::GetRelativePath($publishRoot, $file.FullName).Replace('\', '/')
    if ($nativeSourceFiles.Contains($relative)) { continue }
    $destination = Join-Path $stagingRoot $relative
    Assert-ArtifactPath $destination
    New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
    Copy-Item -LiteralPath $file.FullName -Destination $destination
    $copyHash = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
    if ($reviewedHashes[$relative] -ne $copyHash) { throw 'A publish file changed after privacy review.' }
    $manifestFiles.Add([pscustomobject]@{ path = $relative; bytes = (Get-Item -LiteralPath $destination).Length; sha256 = $copyHash.ToLowerInvariant() })
}
$report = [ordered]@{
    formatVersion = 1
    passed = $true
    scannedFiles = $files.Count - $nativeSourceArchives.Count
    verifiedUpstreamSourceArchives = $nativeSourceArchives.Count
    findings = 0
    reviewedUpstreamPatternMatches = $reviewedUpstreamFindings
    checks = @('explicit-file-and-directory-allowlist', 'no-filesystem-links', 'no-debug-symbols-or-runtime-data', 'utf8-and-utf16-private-patterns', 'local-build-root', 'additional-private-values', 'zip-member-and-content-verification')
    additionalValuesSupplied = @($ExtraForbiddenValues | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count
    limitation = 'Pattern checks cannot prove the absence of every identifying detail. Compressed upstream source archives are inventory/hash verified, not text-scanned. Exact immutable upstream paths/hashes/categories have documented exceptions for public CI paths, a crate URL, self-test keys and format/algorithm labels. Runtime license attribution is preserved.'
}
$reportPath = Join-Path $stagingRoot 'PRIVACY-REPORT.json'
$report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $reportPath -Encoding utf8
$manifestFiles.Add([pscustomobject]@{ path = 'PRIVACY-REPORT.json'; bytes = (Get-Item -LiteralPath $reportPath).Length; sha256 = (Get-FileHash -LiteralPath $reportPath -Algorithm SHA256).Hash.ToLowerInvariant() })
$manifest = [ordered]@{ formatVersion = 1; project = 'iPhone Control'; version = $Version; platform = 'win-x64'; files = $manifestFiles.ToArray() }
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $stagingRoot 'RELEASE-MANIFEST.json') -Encoding utf8

Set-PublicStagingMetadata $stagingRoot
New-PublicZipFromDirectory -SourceDirectory $stagingRoot -DestinationZip $zipTemp
$archive = [IO.Compression.ZipFile]::OpenRead($zipTemp)
try {
    $expectedNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($file in $manifestFiles) { [void]$expectedNames.Add($file.path) }
    [void]$expectedNames.Add('RELEASE-MANIFEST.json')
    if ($archive.Entries.Count -ne $expectedNames.Count) { throw 'Release ZIP member count does not match the reviewed files.' }
    foreach ($entry in $archive.Entries) {
        Assert-PublicZipEntryMetadata $entry
        if (-not $expectedNames.Remove($entry.FullName)) { throw 'Release ZIP contains an unexpected or duplicate member.' }
        $stream = $entry.Open()
        $hasher = [Security.Cryptography.SHA256]::Create()
        try { $hash = [Convert]::ToHexString($hasher.ComputeHash($stream)) }
        finally { $stream.Dispose(); $hasher.Dispose() }
        if ($hash -ne (Get-FileHash -LiteralPath (Join-Path $stagingRoot $entry.FullName) -Algorithm SHA256).Hash) { throw 'Release ZIP content differs from the reviewed files.' }
    }
} finally { $archive.Dispose() }

Assert-ArtifactPath $stagingRoot
Assert-ArtifactPath $finalRoot
Move-Item -LiteralPath $stagingRoot -Destination $finalRoot
[IO.File]::Move($zipTemp, $zipPath)
if ($sourcePackage) {
    [IO.File]::Move($sourceZipTemp, $sourceZipPath)
    [IO.File]::WriteAllText($sourceChecksumPath, ($sourcePackage.sha256 + '  ' + [IO.Path]::GetFileName($sourceZipPath) + [Environment]::NewLine))
}
$zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($checksumPath, ($zipHash + '  ' + [IO.Path]::GetFileName($zipPath) + [Environment]::NewLine))
Set-PublicStagingMetadata $finalRoot
foreach ($publicFile in @($zipPath, $checksumPath)) { Set-PublicFileMetadata $publicFile }
if ($sourcePackage) {
    foreach ($publicFile in @($sourceZipPath, $sourceChecksumPath)) { Set-PublicFileMetadata $publicFile }
}
[pscustomobject]@{
    version = $Version
    releaseDirectory = $finalRoot
    releaseZip = $zipPath
    checksumFile = $checksumPath
    releaseFiles = $manifestFiles.Count + 1
    privacyCheckPassed = $true
    zipSha256 = $zipHash
    airPlayIncluded = $nativeFiles.Count -gt 0
    airPlayPythonIncluded = $pythonFiles.Count -gt 0
    nativeSourceZip = if ($sourcePackage) { $sourceZipPath } else { $null }
    nativeSourceSha256 = if ($sourcePackage) { $sourcePackage.sha256 } else { $null }
}


