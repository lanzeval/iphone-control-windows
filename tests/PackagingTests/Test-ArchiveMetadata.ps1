#requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $project 'scripts/ZipMetadataPolicy.ps1')
. (Join-Path $project 'scripts/CompanionSourcePackage.ps1')
$fixture = Join-Path $project ('.tools/archive-metadata-tests/' + [guid]::NewGuid().ToString('N'))
$inputRoot = Join-Path $fixture 'input'
New-Item -ItemType Directory -Path (Join-Path $inputRoot 'docs') -Force | Out-Null
$checks = 0
function Check([bool]$Value, [string]$Message) { if (-not $Value) { throw $Message }; $script:checks++ }
function Must-Reject([scriptblock]$Action) {
    $rejected = $false
    try { & $Action | Out-Null } catch { $rejected = $true }
    Check $rejected 'An unsafe or overwritten archive input was accepted.'
}
function Check-ZipHeaders([string]$Path) {
    $data = [IO.File]::ReadAllBytes($Path)
    $end = $data.Length - 22
    Check ([BitConverter]::ToUInt32($data, $end) -eq 0x06054b50 -and [BitConverter]::ToUInt16($data, $end + 20) -eq 0) 'Archive comment or unexpected trailing metadata was serialized.'
    $count = [BitConverter]::ToUInt16($data, $end + 10)
    $cursor = [long][BitConverter]::ToUInt32($data, $end + 16)
    for ($index = 0; $index -lt $count; $index++) {
        if ([BitConverter]::ToUInt32($data, $cursor) -ne 0x02014b50) { throw 'Malformed fixture ZIP central directory.' }
        $nameLength = [BitConverter]::ToUInt16($data, $cursor + 28)
        $extraLength = [BitConverter]::ToUInt16($data, $cursor + 30)
        $commentLength = [BitConverter]::ToUInt16($data, $cursor + 32)
        $local = [long][BitConverter]::ToUInt32($data, $cursor + 42)
        Check ($extraLength -eq 0 -and $commentLength -eq 0 -and [BitConverter]::ToUInt16($data, $local + 28) -eq 0) 'Entry comments or inherited ZIP extra fields were serialized.'
        $cursor += 46 + $nameLength + $extraLength + $commentLength
    }
}

$textFile = Join-Path $inputRoot 'docs/readme.md'
[IO.File]::WriteAllText($textFile, 'Synthetic public fixture.')
# Keep a nested archive with deliberately different upstream metadata. Its bytes
# must survive wrapper normalization without weakening pinned-archive checks.
$nestedPath = Join-Path $inputRoot 'original.zip'
$nested = [IO.Compression.ZipFile]::Open($nestedPath, [IO.Compression.ZipArchiveMode]::Create)
try {
    $entry = $nested.CreateEntry('original.txt')
    $entry.LastWriteTime = [DateTimeOffset]::new(2001, 2, 3, 4, 5, 6, [TimeSpan]::Zero)
    $entry.ExternalAttributes = 32
    $writer = [IO.StreamWriter]::new($entry.Open())
    try { $writer.Write('Unchanged upstream fixture.') } finally { $writer.Dispose() }
} finally { $nested.Dispose() }
$nestedHash = (Get-FileHash -LiteralPath $nestedPath).Hash
$contentHash = (Get-FileHash -LiteralPath $textFile).Hash
[IO.File]::SetLastWriteTimeUtc($textFile, [datetime]::new(2020, 3, 4, 5, 6, 8, [DateTimeKind]::Utc))
[IO.File]::SetAttributes($textFile, [IO.FileAttributes]::ReadOnly)
$firstZip = Join-Path $fixture 'first.zip'
New-PublicZipFromDirectory $inputRoot $firstZip
[IO.File]::SetAttributes($textFile, [IO.FileAttributes]::Normal)
[IO.File]::SetLastWriteTimeUtc($textFile, [datetime]::new(2025, 5, 6, 7, 8, 10, [DateTimeKind]::Utc))
$secondZip = Join-Path $fixture 'second.zip'
New-PublicZipFromDirectory $inputRoot $secondZip
Check ((Get-FileHash -LiteralPath $firstZip).Hash -ceq (Get-FileHash -LiteralPath $secondZip).Hash) 'Local dates or file attributes changed otherwise identical public archive bytes.'
$archive = [IO.Compression.ZipFile]::OpenRead($firstZip)
try {
    Check ($archive.Entries.Count -eq 2) 'Normalizing metadata changed archive membership.'
    foreach ($entry in $archive.Entries) { Assert-PublicZipEntryMetadata $entry }
    $stream = $archive.GetEntry('original.zip').Open()
    try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) } finally { $stream.Dispose() }
    Check ($hash -ceq $nestedHash) 'Pinned nested archive bytes were rewritten.'
} finally { $archive.Dispose() }
Check-ZipHeaders $firstZip
Must-Reject { New-PublicZipFromDirectory $inputRoot $firstZip }
Must-Reject { New-PublicZipFromDirectory $inputRoot (Join-Path $inputRoot 'recursive.zip') }
Set-PublicStagingMetadata $inputRoot
$fixed = [datetime]::new(1980, 1, 1, 0, 0, 0, [DateTimeKind]::Utc)
$normalized = Get-Item -LiteralPath $textFile
Check ($normalized.CreationTimeUtc -eq $fixed -and $normalized.LastWriteTimeUtc -eq $fixed -and $normalized.LastAccessTimeUtc -eq $fixed) 'Staged local timestamps were not normalized.'
Check ($normalized.Attributes -eq [IO.FileAttributes]::Normal) 'Staged local file attributes were not cleared.'
Check ((Get-Item -LiteralPath $inputRoot).LastWriteTimeUtc -eq $fixed) 'Staged directory timestamps were not normalized.'
Check ((Get-FileHash -LiteralPath $textFile).Hash -ceq $contentHash -and (Get-FileHash -LiteralPath $nestedPath).Hash -ceq $nestedHash) 'Staging normalization changed content bytes.'

$badZip = Join-Path $fixture 'bad.zip'
$archive = [IO.Compression.ZipFile]::Open($badZip, [IO.Compression.ZipArchiveMode]::Create)
try {
    $entry = $archive.CreateEntry('fixture.txt')
    $entry.LastWriteTime = [DateTimeOffset]::new(2001, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
    Must-Reject { Assert-PublicZipEntryMetadata $entry }
    Set-PublicZipEntryMetadata $entry
    $entry.ExternalAttributes = 32
    Must-Reject { Assert-PublicZipEntryMetadata $entry }
} finally { $archive.Dispose() }

$nativeRoot = Join-Path $fixture 'native'
$nativeRelative = 'airplay-runtime/sources/fixture.zip'
New-Item -ItemType Directory -Path (Join-Path $nativeRoot 'airplay-runtime/sources') -Force | Out-Null
Copy-Item -LiteralPath $nestedPath -Destination (Join-Path $nativeRoot $nativeRelative)
$hashes = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$hashes.Add($nativeRelative, $nestedHash)
$companionPath = Join-Path $fixture 'companion.zip'
$companion = New-VerifiedCompanionSourceZip -SourceRoot $nativeRoot -RelativePaths @($nativeRelative) -ReviewedHashes $hashes -DestinationZip $companionPath -Version '0.6.0-beta.1'
Check ($companion.sourceFiles -eq 1 -and $companion.archiveFiles -eq 3) 'Companion metadata altered reviewed membership.'
Check-ZipHeaders $companionPath

$artifactRoot = Join-Path $fixture 'artifacts'
$one = Get-PublicArchiveLocation $artifactRoot '0.6.0-beta.1' source -StableAssetNames
$two = Get-PublicArchiveLocation $artifactRoot '0.6.0-beta.1' source -StableAssetNames
Check ($one.BaseName -ceq 'iphone-control-v0.6.0-beta.1-source' -and $one.BaseName -ceq $two.BaseName) 'Public source names are not stable.'
Check ($one.ArtifactRoot -cne $two.ArtifactRoot -and $one.ArtifactRoot.StartsWith($artifactRoot + [IO.Path]::DirectorySeparatorChar)) 'Stable names share or escape their local export destination.'
$binary = Get-PublicArchiveLocation $artifactRoot '0.6.0-beta.1' win-x64 -StableAssetNames
Check ($binary.BaseName -ceq 'iphone-control-v0.6.0-beta.1-win-x64') 'Public binary names are not stable.'
$legacy = Get-PublicArchiveLocation $artifactRoot '0.6.0-beta.1' source
Check ($legacy.ArtifactRoot -ceq $artifactRoot -and $legacy.BaseName.Contains($legacy.Stamp)) 'Default uniquely stamped export behavior changed.'
Initialize-PublicArtifactRoot $one.ArtifactRoot -RequireNew
Must-Reject { Initialize-PublicArtifactRoot $one.ArtifactRoot -RequireNew }

[pscustomobject]@{ passed = $true; checks = $checks; fullExportPerformed = $false }
