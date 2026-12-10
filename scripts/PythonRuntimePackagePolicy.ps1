# Exact upstream archives and derived-file checks for the portable AirPlay Python runtime.
# No interpreter, helper, installer, or package code is executed by this policy.
$script:PythonRuntimePinsPath = Join-Path $PSScriptRoot 'airplay-python-runtime.json'

function Get-AirPlayPythonPins {
    $pins = Get-Content -LiteralPath $script:PythonRuntimePinsPath -Raw | ConvertFrom-Json
    if ($pins.schema -ne 1 -or $pins.python.version -cne '3.14.10' -or $pins.pillow.version -cne '13.0.0') { throw 'Unreviewed AirPlay Python runtime versions.' }
    return $pins
}

function Get-AirPlayPythonPathFile {
    # _pth keeps system site-packages, registry paths, PYTHONPATH and user site out.
    # Do not enable import site or load arbitrary .pth files.
    return "python314.zip`n.`nLib/site-packages`n"
}

function Get-AirPlayPythonNotice {
    return @'
# Portable AirPlay Python runtime

This folder contains unmodified official CPython 3.14.10 Windows x64 binaries and
the official Pillow 13.0.0 CPython 3.14 Windows x64 wheel. Only python314._pth is
changed to load the bundled package folder in isolation. There is no pip, user
site-package import, PATH registration, background installer or global Python
installation. Keep this whole directory with the app.

CPython and its bundled dependency licenses are preserved in LICENSE.txt.
Pillow and its bundled dependency licenses are preserved in
Lib/site-packages/pillow-13.0.0.dist-info/licenses/LICENSE. Original upstream
archives are preserved under vendor/ so file provenance can be checked offline.

This software is based in part on the work of the FreeType Team
(https://freetype.org). The FreeType component is distributed under its FreeType
License (FTL) option, not its alternative GPLv2 option. Its complete notices are
preserved in Pillow's combined license file.

This software is based in part on the work of the Independent JPEG Group.
Pillow's combined notices also cover Brotli, HarfBuzz, Little CMS, libavif and
its bundled codecs, libjpeg-turbo, libpng, libwebp, OpenJPEG, TIFF, liblzma and
zlib-ng. The XZ notice describes GPL/LGPL command-line/build tools that are not
included here; the bundled liblzma library is under 0BSD. Optional libimagequant
and externally loaded FriBiDi are not included in this official Windows wheel.

This runtime supports the AirPlay helper only. USB developer services still
require the separate optional mirroring environment. The native AirPlay
receiver and its corresponding-source obligations are a separate package.

Upstream references:
- https://www.python.org/downloads/release/python-31410/
- https://docs.python.org/3.14/using/windows.html#the-embeddable-package
- https://pypi.org/project/pillow/13.0.0/
- https://pillow.readthedocs.io/en/stable/installation/basic-installation.html
'@.ReplaceLineEndings("`n") + "`n"
}

function Assert-PythonRuntimeNoLinks([string]$Path) {
    $candidate = [IO.Path]::GetFullPath($Path)
    while (-not (Test-Path -LiteralPath $candidate)) {
        $parent = Split-Path -Parent $candidate
        if (-not $parent -or $parent -eq $candidate) { throw 'Cannot resolve runtime path ancestry.' }
        $candidate = $parent
    }
    $entry = Get-Item -LiteralPath $candidate -Force
    while ($null -ne $entry) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Python runtime paths cannot traverse filesystem links.' }
        $entry = if ($entry -is [IO.DirectoryInfo]) { $entry.Parent } else { $entry.Directory }
    }
}

function Get-PythonArchiveEntries([string]$ArchivePath, [string]$Prefix = '', [string]$ExpectedSha256 = '') {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    # Hold the same read-only file handle through hash verification and extraction
    # inventory so entry hashes cannot come from a swapped vendor archive.
    $archiveStream = [IO.File]::Open($ArchivePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    $archive = $null
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $entries = [Collections.Generic.List[object]]::new()
    [long]$total = 0
    try {
        if ($ExpectedSha256) {
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($archiveStream)) -ine $ExpectedSha256) { throw 'Python runtime vendor archive failed its pinned hash check.' }
            $archiveStream.Position = 0
        }
        $archive = [IO.Compression.ZipArchive]::new($archiveStream, [IO.Compression.ZipArchiveMode]::Read, $true)
        if ($archive.Entries.Count -gt 2000) { throw 'Unexpected number of Python runtime archive entries.' }
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName
            if ($name -cnotmatch '^[A-Za-z0-9_.+/-]+$' -or $name.StartsWith('/') -or $name.Split('/') -contains '..' -or $name.Split('/') -contains '.') { throw 'Unsafe Python runtime archive path.' }
            if ((($entry.ExternalAttributes -shr 16) -band 0xF000) -eq 0xA000 -or ($entry.ExternalAttributes -band 0x400)) { throw 'Runtime archives cannot contain filesystem links.' }
            if ($name.EndsWith('/')) { continue }
            if (-not $seen.Add($name) -or $name.Split('/') -contains '') { throw 'Duplicate or noncanonical runtime archive path.' }
            $total += $entry.Length
            if ($entry.Length -gt 50MB -or $total -gt 250MB) { throw 'Runtime archive exceeded its extraction limits.' }
            $stream = $entry.Open()
            try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() } finally { $stream.Dispose() }
            $entries.Add([pscustomobject]@{ path = $Prefix + $name; entry = $name; size = $entry.Length; sha256 = $hash })
        }
    } finally { if ($null -ne $archive) { $archive.Dispose() }; $archiveStream.Dispose() }
    return $entries.ToArray()
}

function Get-PythonRuntimeExpectedFiles([string]$Root) {
    $pins = Get-AirPlayPythonPins
    $expected = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    foreach ($packageName in @('python', 'pillow')) {
        $package = $pins.$packageName
        $relative = 'vendor/' + $package.archive
        $archive = Join-Path $Root $relative
        if (-not (Test-Path -LiteralPath $archive -PathType Leaf) -or (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ine $package.sha256) { throw 'Python runtime vendor archive failed its pinned hash check.' }
        $expected.Add($relative, [pscustomobject]@{ path = $relative; size = (Get-Item -LiteralPath $archive).Length; sha256 = $package.sha256 })
        $prefix = if ($packageName -eq 'pillow') { 'Lib/site-packages/' } else { '' }
        foreach ($record in Get-PythonArchiveEntries $archive $prefix $package.sha256) {
            if ($expected.ContainsKey($record.path)) { throw 'Runtime archives overlap.' }
            $expected.Add($record.path, $record)
        }
    }
    foreach ($generated in @(@{path='python314._pth';text=(Get-AirPlayPythonPathFile)}, @{path='NOTICE.md';text=(Get-AirPlayPythonNotice)})) {
        $bytes = [Text.UTF8Encoding]::new($false).GetBytes($generated.text)
        $expected[$generated.path] = [pscustomobject]@{ path=$generated.path; size=$bytes.Length; sha256=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant() }
    }
    return ,$expected
}

function Get-PythonRuntimePackageInventory([Parameter(Mandatory)][string]$RuntimeDirectory) {
    $root = [IO.Path]::GetFullPath($RuntimeDirectory)
    Assert-PythonRuntimeNoLinks $root
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw 'The Python runtime directory is missing.' }
    $files = [Collections.Generic.Dictionary[string,IO.FileInfo]]::new([StringComparer]::Ordinal)
    $caseNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    function Visit-PythonRuntime([string]$Directory) {
        foreach ($entry in Get-ChildItem -LiteralPath $Directory -Force) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The Python runtime contains a filesystem link.' }
            if ($entry.PSIsContainer) { Visit-PythonRuntime $entry.FullName; continue }
            $relative = [IO.Path]::GetRelativePath($root, $entry.FullName).Replace('\','/')
            if (-not $caseNames.Add($relative)) { throw 'Ambiguous Python runtime file casing.' }
            $files.Add($relative, $entry)
        }
    }
    Visit-PythonRuntime $root
    if (-not $files.ContainsKey('runtime-manifest.json')) { throw 'Python runtime manifest is missing.' }
    $expected = Get-PythonRuntimeExpectedFiles $root
    if ($files.Count -ne $expected.Count + 1) { throw 'The Python runtime contains missing or unexpected files, including possible private state.' }
    foreach ($record in $expected.Values) {
        if (-not $files.ContainsKey($record.path) -or $files[$record.path].Length -ne $record.size -or (Get-FileHash -LiteralPath $files[$record.path].FullName -Algorithm SHA256).Hash -ine $record.sha256) { throw 'A Python runtime file differs from its reviewed upstream or generated bytes.' }
    }
    # Parse and hash this exact byte snapshot. Do not hash a second file read after
    # validation: exporters need to bind copying to the metadata actually checked.
    $manifestBytes = [IO.File]::ReadAllBytes($files['runtime-manifest.json'].FullName)
    $manifest = ([Text.UTF8Encoding]::new($false, $true).GetString($manifestBytes).TrimStart([char]0xFEFF)) | ConvertFrom-Json
    $pins = Get-AirPlayPythonPins
    if (@($manifest.PSObject.Properties.Name | Where-Object { $_ -notin @('schema','pythonVersion','pillowVersion','files') }).Count -gt 0 -or $manifest.schema -ne 1 -or $manifest.pythonVersion -cne $pins.python.version -or $manifest.pillowVersion -cne $pins.pillow.version) { throw 'Unrecognized Python runtime manifest metadata.' }
    $listed = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($record in $manifest.files) {
        if (@($record.PSObject.Properties.Name | Where-Object { $_ -notin @('path','size','sha256') }).Count -gt 0 -or -not $expected.ContainsKey([string]$record.path) -or -not $listed.Add([string]$record.path)) { throw 'Unexpected Python runtime manifest entry.' }
        $baseline = $expected[[string]$record.path]
        if ([long]$record.size -ne $baseline.size -or [string]$record.sha256 -cne $baseline.sha256) { throw 'Python runtime manifest does not describe the verified bytes.' }
    }
    if ($listed.Count -ne $expected.Count) { throw 'The Python runtime manifest is incomplete.' }
    $hashes = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($record in $expected.Values) { $hashes.Add($record.path, $record.sha256) }
    $hashes.Add('runtime-manifest.json', [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($manifestBytes)).ToLowerInvariant())
    return [pscustomobject]@{ Root=$root; Files=@($files.Keys | Sort-Object); Hashes=$hashes; PythonVersion=$pins.python.version; PillowVersion=$pins.pillow.version; UpstreamVerified=$true }
}

function Copy-PythonRuntimePackage([Parameter(Mandatory)][string]$SourceDirectory, [Parameter(Mandatory)][string]$DestinationDirectory) {
    $source = Get-PythonRuntimePackageInventory $SourceDirectory
    $destination = [IO.Path]::GetFullPath($DestinationDirectory)
    Assert-PythonRuntimeNoLinks $destination
    if ($destination -eq $source.Root -or $destination.StartsWith($source.Root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or $source.Root.StartsWith($destination + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Python runtime source and destination cannot overlap.' }
    if (Test-Path -LiteralPath $destination) {
        if (-not (Test-Path -LiteralPath $destination -PathType Container) -or @(Get-ChildItem -LiteralPath $destination -Force).Count -gt 0) { throw 'Copy Python into a fresh, empty destination.' }
    }
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    foreach ($relative in $source.Files) {
        $target = Join-Path $destination $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $source.Root $relative) -Destination $target
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ine $source.Hashes[$relative]) { throw 'A Python runtime file changed after its source inventory was verified.' }
    }
    return Get-PythonRuntimePackageInventory $destination
}
