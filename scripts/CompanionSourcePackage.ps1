# Streaming companion archive creation. The caller must first pass the native
# corresponding-source inventory and privacy review; this is not a gate bypass.
. (Join-Path $PSScriptRoot 'ZipMetadataPolicy.ps1')
function New-VerifiedCompanionSourceZip {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$SourceRoot,
        [Parameter(Mandatory)][string[]]$RelativePaths,
        [Parameter(Mandatory)][Collections.IDictionary]$ReviewedHashes,
        [Parameter(Mandatory)][string]$DestinationZip,
        [Parameter(Mandatory)][string]$Version
    )
    $source = [IO.Path]::GetFullPath($SourceRoot)
    $entries = [Collections.Generic.List[object]]::new()
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($relative in $RelativePaths) {
        if ($relative -cnotmatch '^airplay-runtime/sources/[A-Za-z0-9_./+@~-]+$' -or
            @($relative.Split('/') | Where-Object { $_ -in @('', '.', '..') }).Count -gt 0 -or -not $seen.Add($relative)) {
            throw 'Invalid or duplicate corresponding-source archive member.'
        }
        if (-not $ReviewedHashes.ContainsKey($relative)) { throw 'Corresponding source was not reviewed before archiving.' }
        $path = Join-Path $source $relative
        $file = Get-Item -LiteralPath $path -ErrorAction Stop
        if ($file.PSIsContainer) { throw 'Expected a corresponding-source file.' }
        $ancestor = $file
        while ($null -ne $ancestor) {
            if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Corresponding-source archives cannot follow filesystem links.' }
            $ancestor = if ($ancestor -is [IO.FileInfo]) { $ancestor.Directory } else { $ancestor.Parent }
        }
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ine $ReviewedHashes[$relative]) { throw 'Corresponding source changed after review.' }
        $entries.Add([pscustomobject]@{ path = $relative; bytes = $file.Length; sha256 = ([string]$ReviewedHashes[$relative]).ToLowerInvariant() })
    }
    if ($entries.Count -eq 0) { throw 'A corresponding-source archive cannot be empty.' }
    $readme = @"
# iPhone Control $Version - corresponding native sources

This archive accompanies the matching Windows download. Publishers must provide
this archive alongside that download, with equivalent access and no extra charge.
It is not needed to run the app. It contains the native receiver's exact source
archives, patches, recipes and provenance. Keep all upstream licenses intact.

To reconstruct the complete staged native package, extract this archive into the
same directory as the Windows package. The airplay-runtime/sources tree restores
the files listed by that package's source-availability and package manifests.
Read the build instructions and provenance inside that tree before rebuilding.

The original application/helper source is supplied in the separate source ZIP.
This archive is not an independently verified reproducible-build certificate.
"@
    $metadata = [ordered]@{ formatVersion = 1; project = 'iPhone Control'; version = $Version; files = $entries.ToArray() }
    $generated = [ordered]@{
        'CORRESPONDING-SOURCE-MANIFEST.json' = ($metadata | ConvertTo-Json -Depth 6)
        'READ-SOURCES.md' = $readme
    }
    $expected = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $stream = [IO.File]::Open($DestinationZip, [IO.FileMode]::CreateNew, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $false)
    try {
        foreach ($entry in $entries) {
            # Already-compressed upstream sources stay byte-for-byte intact.
            $member = $archive.CreateEntry($entry.path, [IO.Compression.CompressionLevel]::NoCompression)
            Set-PublicZipEntryMetadata $member
            $input = [IO.File]::OpenRead((Join-Path $source $entry.path))
            $output = $member.Open()
            try { $input.CopyTo($output) } finally { $output.Dispose(); $input.Dispose() }
            $expected.Add($entry.path, $entry.sha256)
        }
        foreach ($item in $generated.GetEnumerator()) {
            $bytes = [Text.Encoding]::UTF8.GetBytes($item.Value)
            $member = $archive.CreateEntry($item.Key, [IO.Compression.CompressionLevel]::Optimal)
            Set-PublicZipEntryMetadata $member
            $output = $member.Open()
            try { $output.Write($bytes, 0, $bytes.Length) } finally { $output.Dispose() }
            $expected.Add($item.Key, [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant())
        }
    } finally { $archive.Dispose(); $stream.Dispose() }
    $archive = [IO.Compression.ZipFile]::OpenRead($DestinationZip)
    try {
        if ($archive.Entries.Count -ne $expected.Count) { throw 'Corresponding-source ZIP member count changed.' }
        foreach ($entry in $archive.Entries) {
            Assert-PublicZipEntryMetadata $entry
            if (-not $expected.ContainsKey($entry.FullName)) { throw 'Unexpected corresponding-source ZIP member.' }
            $input = $entry.Open()
            try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($input)) }
            finally { $input.Dispose() }
            if ($hash -ine $expected[$entry.FullName]) { throw 'Corresponding-source ZIP bytes differ from review.' }
            $expected.Remove($entry.FullName) | Out-Null
        }
    } finally { $archive.Dispose() }
    [pscustomobject]@{ sourceFiles = $entries.Count; archiveFiles = $entries.Count + $generated.Count; sha256 = (Get-FileHash -LiteralPath $DestinationZip -Algorithm SHA256).Hash.ToLowerInvariant() }
}
