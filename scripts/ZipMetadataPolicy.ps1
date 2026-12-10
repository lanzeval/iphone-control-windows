# Public wrappers do not inherit workstation timestamps, attributes, comments or
# ZIP extra fields from files or nested archives. Source/archive bytes are not
# rewritten; pinned upstream archives retain their independently verified bytes.
function Get-PublicArchiveLocation {
    param(
        [Parameter(Mandatory)][string]$ArtifactDirectory,
        [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')][string]$Version,
        [Parameter(Mandatory)][ValidateSet('source', 'win-x64')][string]$Kind,
        [switch]$StableAssetNames
    )
    $stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssZ') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    $root = [IO.Path]::GetFullPath($ArtifactDirectory)
    $name = 'iphone-control-v' + $Version + '-' + $stamp + '-' + $Kind
    if ($StableAssetNames) {
        # Local review folders remain unique; public asset names reveal no local
        # build timestamp or random identifier and never overwrite older exports.
        $root = Join-Path $root ('github-release-' + $stamp)
        $name = 'iphone-control-v' + $Version + '-' + $Kind
    }
    [pscustomobject]@{ ArtifactRoot = $root; Stamp = $stamp; BaseName = $name }
}

function Initialize-PublicArtifactRoot {
    param([Parameter(Mandatory)][string]$Path, [switch]$RequireNew)
    if ($RequireNew -and (Test-Path -LiteralPath $Path)) { throw 'Use a new public export directory.' }
    $existing = [IO.Path]::GetFullPath($Path)
    while (-not (Test-Path -LiteralPath $existing)) { $existing = Split-Path -Parent $existing }
    $ancestor = Get-Item -LiteralPath $existing
    if (-not $ancestor.PSIsContainer) { throw 'The export parent must be a directory.' }
    while ($null -ne $ancestor) {
        if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Public export paths cannot traverse filesystem links.' }
        $ancestor = $ancestor.Parent
    }
    New-Item -ItemType Directory -Path $Path -Force | Out-Null
}

function Get-PublicStagingEntries {
    param([Parameter(Mandatory)][string]$Directory)
    $root = Get-Item -LiteralPath $Directory -ErrorAction Stop
    if (-not $root.PSIsContainer) { throw 'Public staging must be a directory.' }
    function Visit-PublicStaging([IO.DirectoryInfo]$Item) {
        if ($Item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Public staging cannot contain filesystem links.' }
        $Item
        foreach ($child in Get-ChildItem -LiteralPath $Item.FullName -Force) {
            if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Public staging cannot contain filesystem links.' }
            if ($child.PSIsContainer) { Visit-PublicStaging $child } else { $child }
        }
    }
    Visit-PublicStaging $root
}

function Set-PublicFileMetadata {
    param([Parameter(Mandatory)][string]$Path)
    $file = Get-Item -LiteralPath $Path -ErrorAction Stop
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Expected an ordinary public file.' }
    $fixed = [datetime]::new(1980, 1, 1, 0, 0, 0, [DateTimeKind]::Utc)
    [IO.File]::SetAttributes($file.FullName, [IO.FileAttributes]::Normal)
    [IO.File]::SetCreationTimeUtc($file.FullName, $fixed)
    [IO.File]::SetLastWriteTimeUtc($file.FullName, $fixed)
    [IO.File]::SetLastAccessTimeUtc($file.FullName, $fixed)
}

function Set-PublicStagingMetadata {
    param([Parameter(Mandatory)][string]$Directory)
    $entries = @(Get-PublicStagingEntries $Directory)
    foreach ($entry in $entries | Where-Object { -not $_.PSIsContainer }) { Set-PublicFileMetadata $entry.FullName }
    $fixed = [datetime]::new(1980, 1, 1, 0, 0, 0, [DateTimeKind]::Utc)
    foreach ($entry in $entries | Where-Object PSIsContainer | Sort-Object { $_.FullName.Length } -Descending) {
        [IO.Directory]::SetCreationTimeUtc($entry.FullName, $fixed)
        [IO.Directory]::SetLastWriteTimeUtc($entry.FullName, $fixed)
        [IO.Directory]::SetLastAccessTimeUtc($entry.FullName, $fixed)
    }
}

function Set-PublicZipEntryMetadata {
    param([Parameter(Mandatory)][IO.Compression.ZipArchiveEntry]$Entry)
    $Entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
    $Entry.ExternalAttributes = 0
    # New entries have no copied extra fields or comments. Comment is available
    # only in newer .NET runtimes; clearing it explicitly is harmless there.
    if ($Entry.PSObject.Properties.Name -contains 'Comment') { $Entry.Comment = '' }
}

function Assert-PublicZipEntryMetadata {
    param([Parameter(Mandatory)][IO.Compression.ZipArchiveEntry]$Entry)
    # ZIP DOS dates carry no timezone. Compare wall-clock components, not the
    # reader's local DateTimeOffset attached to those components.
    if ($Entry.LastWriteTime.DateTime -ne [datetime]::new(1980, 1, 1) -or $Entry.ExternalAttributes -ne 0) {
        throw 'Public ZIP entry metadata is not normalized.'
    }
    if ($Entry.PSObject.Properties.Name -contains 'Comment' -and $Entry.Comment.Length -ne 0) {
        throw 'Public ZIP entry has an unexpected comment.'
    }
}

function New-PublicZipFromDirectory {
    param([Parameter(Mandatory)][string]$SourceDirectory, [Parameter(Mandatory)][string]$DestinationZip)
    $root = [IO.Path]::GetFullPath($SourceDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar)
    $zip = [IO.Path]::GetFullPath($DestinationZip)
    if ($zip.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'A public archive cannot be created inside its input directory.'
    }
    $files = @(Get-PublicStagingEntries $root | Where-Object { -not $_.PSIsContainer } | Sort-Object FullName)
    $output = [IO.File]::Open($zip, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    $archive = [IO.Compression.ZipArchive]::new($output, [IO.Compression.ZipArchiveMode]::Create, $false)
    try {
        foreach ($file in $files) {
            $relative = [IO.Path]::GetRelativePath($root, $file.FullName).Replace('\', '/')
            $entry = $archive.CreateEntry($relative, [IO.Compression.CompressionLevel]::Optimal)
            Set-PublicZipEntryMetadata $entry
            $input = [IO.File]::OpenRead($file.FullName)
            $member = $entry.Open()
            try { $input.CopyTo($member) } finally { $member.Dispose(); $input.Dispose() }
        }
    } finally { $archive.Dispose(); $output.Dispose() }
}
