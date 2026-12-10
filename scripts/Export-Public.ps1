#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')][string]$Version = '0.6.0-beta.1',
    [string[]]$ExtraForbiddenValues = @(),
    [switch]$CheckOnly,
    [switch]$StableAssetNames
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'PublicSourcePolicy.ps1')
. (Join-Path $PSScriptRoot 'ZipMetadataPolicy.ps1')
$projectRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$location = Get-PublicArchiveLocation -ArtifactDirectory (Join-Path $projectRoot 'artifacts') -Version $Version -Kind source -StableAssetNames:$StableAssetNames
$artifactRoot = $location.ArtifactRoot
$stamp = $location.Stamp
$baseName = $location.BaseName
$stagingRoot = Join-Path $artifactRoot ('.staging-' + $stamp)
$finalRoot = Join-Path $artifactRoot $baseName
$zipTemp = Join-Path $artifactRoot ('.staging-' + $stamp + '.zip')
$zipPath = Join-Path $artifactRoot ($baseName + '.zip')
$checksumPath = Join-Path $artifactRoot ($baseName + '.sha256')
$rootFiles = @('README.md', 'CHANGELOG.md', 'LICENSE', 'SECURITY.md', 'CONTRIBUTING.md', '.gitignore', '.gitattributes', '.editorconfig', 'Directory.Build.props', 'Directory.Build.targets', 'global.json', 'NuGet.Config', 'Open iPhone Control.cmd')
$sourceDirectories = @('src', 'tests', 'scripts', 'docs', '.github', 'native')
$allowedExtensions = @('.cs', '.csproj', '.props', '.targets', '.manifest', '.md', '.json', '.sln', '.slnx', '.yml', '.yaml', '.ps1', '.cmd', '.txt')
$blockedSegments = @('.git', '.tools', 'bin', 'obj', 'output', 'diagnostics', 'logs', 'screenshots', 'recordings', 'captures', 'artifacts', '.vs', '.vscode', '.idea', '__pycache__', '.pytest_cache', '.venv', 'venv', 'developer-image', 'state', 'tmp')
$included = [Collections.Generic.List[IO.FileInfo]]::new()

function Assert-ContainedArtifactPath([string]$Candidate) {
    $resolved = [IO.Path]::GetFullPath($Candidate)
    $boundary = [IO.Path]::GetFullPath($artifactRoot) + [IO.Path]::DirectorySeparatorChar
    if (-not $resolved.StartsWith($boundary, [StringComparison]::OrdinalIgnoreCase)) { throw 'An export destination is outside the intended artifacts directory.' }
}

function Add-SourceTree([string]$Directory) {
    $directoryInfo = Get-Item -LiteralPath $Directory
    if (($directoryInfo.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Source export does not follow filesystem links.' }
    foreach ($entry in Get-ChildItem -LiteralPath $Directory -Force) {
        if ($entry.Name -in $blockedSegments) { continue }
        if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Source export does not follow filesystem links.' }
        if ($entry.PSIsContainer) { Add-SourceTree $entry.FullName; continue }
        $relative = [IO.Path]::GetRelativePath($projectRoot, $entry.FullName).Replace('\', '/')
        if (-not (Test-PublicSourceMember $relative)) { continue }
        $included.Add($entry)
    }
}

foreach ($destination in @($stagingRoot, $finalRoot, $zipTemp, $zipPath, $checksumPath)) { Assert-ContainedArtifactPath $destination }
foreach ($rootName in $rootFiles) {
    $path = Join-Path $projectRoot $rootName
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        $file = Get-Item -LiteralPath $path
        if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'A root source file is a filesystem link.' }
        $included.Add($file)
    }
}
foreach ($directory in $sourceDirectories) {
    $path = Join-Path $projectRoot $directory
    if (Test-Path -LiteralPath $path -PathType Container) { Add-SourceTree $path }
}
if ($included.Count -eq 0) { throw 'No source files were found.' }
$allowedPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($file in $included) { [void]$allowedPaths.Add([IO.Path]::GetRelativePath($projectRoot, $file.FullName).Replace('\', '/')) }
if (Test-Path -LiteralPath (Join-Path $projectRoot 'native/airplay')) {
    $nativePin = Get-Content -LiteralPath (Join-Path $projectRoot 'native/airplay/upstream.json') -Raw | ConvertFrom-Json
    if ($nativePin.PSObject.Properties.Name -notcontains 'source_archive') { throw 'The native source export requires its exact pinned upstream archive.' }
    $nativeArchive = 'native/airplay/' + [string]$nativePin.source_archive.path
    foreach ($required in @('native/airplay/LICENSE', 'native/airplay/Build.ps1', 'native/airplay/phone_pipe.c', 'native/airplay/phone_pipe.h', 'native/airplay/phone_diagnostics.h', 'native/airplay/uxplay-bridge.patch', 'native/airplay/stage_runtime.py', 'native/airplay/tests/CMakeLists.txt', 'native/airplay/tests/test_diagnostics.py', 'native/airplay/tests/auth_regression.c', 'native/airplay/tests/test_auth_regression.py', $nativeArchive, 'scripts/mirroring/airplay_receiver.py', 'tests/mirroring/test_airplay_receiver.py')) {
        if (-not $allowedPaths.Contains($required)) { throw 'The native source export is missing required bridge/source materials.' }
    }
    [void](Test-PinnedAirPlayArchive $projectRoot $nativeArchive)
}
if ((Test-Path -LiteralPath (Join-Path $projectRoot '.git')) -and (Get-Command git -ErrorAction SilentlyContinue)) {
    $tracked = @(& git -C $projectRoot -c core.quotepath=false ls-files)
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect tracked source filenames.' }
    # A repository created from an earlier source ZIP may track its generated manifest.
    # Regenerate that one file rather than treating it as an input or hashing it into itself.
    $unexpected = @($tracked | Where-Object { $_ -ne 'SOURCE-MANIFEST.json' -and -not $allowedPaths.Contains($_) })
    if ($unexpected.Count -gt 0) { throw 'Git tracks files outside the public-source allowlist. Review the staged/tracked file list before exporting.' }
}

Initialize-PublicArtifactRoot -Path $artifactRoot -RequireNew:$StableAssetNames
if ((Get-Item -LiteralPath $artifactRoot).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The artifact directory must not be a filesystem link.' }
New-Item -ItemType Directory -Path $stagingRoot | Out-Null
$manifestFiles = [Collections.Generic.List[object]]::new()
foreach ($sourceFile in $included | Sort-Object FullName) {
    $relative = [IO.Path]::GetRelativePath($projectRoot, $sourceFile.FullName).Replace('\', '/')
    $destination = Join-Path $stagingRoot $relative
    Assert-ContainedArtifactPath $destination
    New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
    Copy-Item -LiteralPath $sourceFile.FullName -Destination $destination
    $copy = Get-Item -LiteralPath $destination
    $manifestFiles.Add([pscustomobject]@{ path = $relative; bytes = $copy.Length; sha256 = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant() })
}
$manifest = [ordered]@{ formatVersion = 1; project = 'iPhone Control'; version = $Version; files = $manifestFiles.ToArray() }
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $stagingRoot 'SOURCE-MANIFEST.json') -Encoding utf8
$scan = & (Join-Path $PSScriptRoot 'Test-PublicPrivacy.ps1') -SourceDirectory $stagingRoot -ExtraForbiddenValues $ExtraForbiddenValues
if (-not $scan.passed) { throw 'Public-source scan did not pass.' }
Set-PublicStagingMetadata $stagingRoot
if ($CheckOnly) {
    [pscustomobject]@{ version = $Version; sourceDirectory = $stagingRoot; sourceFiles = $manifestFiles.Count; privacyCheckPassed = $true; archiveCreated = $false }
    return
}

New-PublicZipFromDirectory -SourceDirectory $stagingRoot -DestinationZip $zipTemp
$archive = [IO.Compression.ZipFile]::OpenRead($zipTemp)
try {
    $expectedZipNames = [Collections.Generic.HashSet[string]]::new($allowedPaths, [StringComparer]::Ordinal)
    [void]$expectedZipNames.Add('SOURCE-MANIFEST.json')
    if ($archive.Entries.Count -ne $expectedZipNames.Count) { throw 'ZIP member count does not match the reviewed source.' }
    foreach ($entry in $archive.Entries) {
        Assert-PublicZipEntryMetadata $entry
        if (-not $expectedZipNames.Remove($entry.FullName)) { throw 'ZIP contains an unexpected or duplicate member.' }
        $expectedFile = Join-Path $stagingRoot $entry.FullName
        $stream = $entry.Open()
        $hasher = [Security.Cryptography.SHA256]::Create()
        try { $hash = [Convert]::ToHexString($hasher.ComputeHash($stream)) }
        finally { $stream.Dispose(); $hasher.Dispose() }
        if ($hash -ne (Get-FileHash -LiteralPath $expectedFile -Algorithm SHA256).Hash) { throw 'ZIP content does not match the reviewed source.' }
    }
} finally { $archive.Dispose() }

# Both absolute destinations were checked under the explicit artifacts boundary above.
Assert-ContainedArtifactPath $finalRoot
Assert-ContainedArtifactPath $stagingRoot
Move-Item -LiteralPath $stagingRoot -Destination $finalRoot
[IO.File]::Move($zipTemp, $zipPath)
$zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($checksumPath, ($zipHash + '  ' + [IO.Path]::GetFileName($zipPath) + [Environment]::NewLine))
Set-PublicStagingMetadata $finalRoot
Set-PublicFileMetadata $zipPath
Set-PublicFileMetadata $checksumPath
[pscustomobject]@{
    version = $Version
    sourceDirectory = $finalRoot
    sourceZip = $zipPath
    checksumFile = $checksumPath
    sourceFiles = $manifestFiles.Count
    privacyCheckPassed = $true
    zipSha256 = $zipHash
}


