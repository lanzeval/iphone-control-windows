# Hash and source-availability checks for the optional native receiver package.
function Get-AirPlayPackageInventory([string]$RuntimeDirectory, [switch]$RequireCorrespondingSource) {
    $root = [IO.Path]::GetFullPath($RuntimeDirectory)
    $ancestor = Get-Item -LiteralPath $root
    while ($null -ne $ancestor) {
        if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Native package paths cannot traverse filesystem links.' }
        $ancestor = $ancestor.Parent
    }
    $all = [Collections.Generic.Dictionary[string,IO.FileInfo]]::new([StringComparer]::OrdinalIgnoreCase)
    function Visit-NativeDirectory([string]$Directory) {
        $item = Get-Item -LiteralPath $Directory
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Native packages cannot contain filesystem links.' }
        foreach ($entry in Get-ChildItem -LiteralPath $Directory -Force) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Native packages cannot contain filesystem links.' }
            if ($entry.PSIsContainer) { Visit-NativeDirectory $entry.FullName; continue }
            $relative = [IO.Path]::GetRelativePath($root, $entry.FullName).Replace('\', '/')
            if ($relative -match '(?:^|/)(?:\.tools|\.git|state|tmp|logs|captures|recordings|screenshots|__pycache__)(?:/|$)') { throw 'Private runtime state cannot be packaged.' }
            $all.Add($relative, $entry)
        }
    }
    Visit-NativeDirectory $root
    foreach ($required in @('uxplay.exe', 'runtime-manifest.json', 'upstream.json', 'README.md', 'licenses/UxPlay/LICENSE', 'source-availability.json')) {
        if (-not $all.ContainsKey($required)) { throw 'Required native files, licenses, or source-availability metadata are missing.' }
    }
    $metadataSnapshots = @{}
    foreach ($metadataPath in @('runtime-manifest.json', 'upstream.json', 'source-availability.json')) {
        $metadataSnapshots[$metadataPath] = [IO.File]::ReadAllBytes($all[$metadataPath].FullName)
    }
    $manifest = [Text.Encoding]::UTF8.GetString($metadataSnapshots['runtime-manifest.json']).TrimStart([char]0xFEFF) | ConvertFrom-Json
    $provenance = [Text.Encoding]::UTF8.GetString($metadataSnapshots['upstream.json']).TrimStart([char]0xFEFF) | ConvertFrom-Json
    $availability = [Text.Encoding]::UTF8.GetString($metadataSnapshots['source-availability.json']).TrimStart([char]0xFEFF) | ConvertFrom-Json
    if ($manifest.schema -ne 1 -or $availability.schema -ne 1 -or $provenance.schema -ne 1) { throw 'Unrecognized native package metadata.' }
    if ($provenance.repository -cne 'https://github.com/FDH2/UxPlay.git' -or $provenance.commit -cnotmatch '^[0-9a-f]{40}$' -or $availability.uxplayCommit -cne $provenance.commit) { throw 'Native source provenance is inconsistent.' }
    $verified = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $verifiedHashes = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($metadataPath in $metadataSnapshots.Keys) {
        $verifiedHashes.Add($metadataPath, [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($metadataSnapshots[$metadataPath])).ToLowerInvariant())
    }
    function Verify-NativeArtifact($Record, [string]$ExpectedKind) {
        $path = [string]$Record.path
        if ([IO.Path]::IsPathRooted($path) -or $path.Contains('\') -or $path.Split('/') -contains '..' -or $path.Split('/') -contains '' -or -not $all.ContainsKey($path)) { throw 'A native artifact path is missing or invalid.' }
        if ($ExpectedKind -eq 'binary' -and $path -cnotmatch '^(?:uxplay\.exe|[A-Za-z0-9_.+-]+\.dll|lib/gstreamer-1\.0/libgst[A-Za-z0-9_.+-]+\.dll|libexec/gstreamer-1\.0/gst-plugin-scanner\.exe)$') { throw 'Unexpected native binary artifact.' }
        if ($ExpectedKind -eq 'source' -and -not $path.StartsWith('sources/', [StringComparison]::Ordinal)) { throw 'Native corresponding source must remain in its dedicated bundle.' }
        if ($ExpectedKind -eq 'license' -and -not $path.StartsWith('licenses/', [StringComparison]::Ordinal)) { throw 'Native licenses must remain in their dedicated directory.' }
        if ($Record.sha256 -cnotmatch '^[0-9a-f]{64}$' -or [long]$Record.size -ne $all[$path].Length -or (Get-FileHash -LiteralPath $all[$path].FullName -Algorithm SHA256).Hash -ine $Record.sha256) { throw 'A native artifact failed hash or size verification.' }
        if (-not $verified.Add($path)) { throw 'Native artifact manifests contain duplicate paths.' }
        $verifiedHashes.Add($path, [string]$Record.sha256)
    }
    foreach ($record in $manifest.files) { Verify-NativeArtifact $record 'binary' }
    if ($manifest.PSObject.Properties.Name -notcontains 'license_files') { throw 'Native license inventory is missing; restage the runtime before copying.' }
    foreach ($record in $manifest.license_files) { Verify-NativeArtifact $record 'license' }
    foreach ($record in $availability.artifacts) { Verify-NativeArtifact $record 'source' }
    foreach ($relative in $all.Keys) {
        if ($relative -cin @('runtime-manifest.json', 'upstream.json', 'README.md', 'source-availability.json', 'package-manifest.json')) { continue }
        if ($relative.StartsWith('licenses/', [StringComparison]::Ordinal)) {
            if (-not $verified.Contains($relative)) { throw 'A native license file is outside its reviewed inventory.' }
            $file = $all[$relative]
            if ($file.Length -gt 2MB -or [IO.File]::ReadAllText($file.FullName).Contains([char]0)) { throw 'Unexpected binary or oversized license file.' }
            continue
        }
        if (-not $verified.Contains($relative)) { throw 'Native package contains a file outside its reviewed artifact inventory.' }
    }
    $expectedPackages = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $expectedPackages.Add('UxPlay', [string]$provenance.commit)
    foreach ($package in $manifest.packages) {
        if (@($package.name).Count -ne 1 -or @($package.version).Count -ne 1) { throw 'Invalid native dependency inventory.' }
        $expectedPackages.Add([string]$package.name[0], [string]$package.version[0])
    }
    $components = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    $incomplete = 0
    foreach ($component in $availability.components) {
        $name = [string]$component.name
        if (-not $expectedPackages.ContainsKey($name) -or $expectedPackages[$name] -cne [string]$component.version -or $components.ContainsKey($name)) { throw 'Native source component versions do not match the shipped binaries.' }
        $components.Add($name, $component)
        $sourceReady = $component.complete -eq $true -and @($component.sources).Count -gt 0 -and @($component.recipes).Count -gt 0
        foreach ($path in (@($component.sources) + @($component.recipes))) {
            if (-not $verified.Contains([string]$path)) { throw 'A source component references an absent or unverified artifact.' }
        }
        if (-not $sourceReady) { $incomplete++ }
    }
    if ($components.Count -ne $expectedPackages.Count) { throw 'Source availability must account for every shipped native dependency.' }
    $complete = $availability.complete -eq $true -and $incomplete -eq 0
    if ($RequireCorrespondingSource -and -not $complete) {
        throw ('AirPlay binary export is blocked: complete corresponding source/build materials are missing for {0} component(s). License texts and upstream URLs alone do not satisfy this package gate.' -f $incomplete)
    }
    # A copied runtime also locks license and metadata bytes, not only PE binaries.
    if ($all.ContainsKey('package-manifest.json')) {
        $lockBytes = [IO.File]::ReadAllBytes($all['package-manifest.json'].FullName)
        $packageLock = [Text.Encoding]::UTF8.GetString($lockBytes).TrimStart([char]0xFEFF) | ConvertFrom-Json
        if ($packageLock.schema -ne 1) { throw 'Unrecognized copied native package lock.' }
        $locked = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($record in $packageLock.files) {
            $path = [string]$record.path
            if ($path -ceq 'package-manifest.json' -or -not $all.ContainsKey($path) -or -not $locked.Add($path) -or $record.sha256 -cnotmatch '^[0-9a-f]{64}$' -or [long]$record.size -ne $all[$path].Length -or (Get-FileHash -LiteralPath $all[$path].FullName -Algorithm SHA256).Hash -ine $record.sha256) { throw 'Copied native package no longer matches its reviewed bytes.' }
            if ($verifiedHashes.ContainsKey($path) -and $verifiedHashes[$path] -ine $record.sha256) { throw 'Copied native package hashes disagree with its artifact inventory.' }
            $verifiedHashes[$path] = [string]$record.sha256
        }
        if ($locked.Count -ne $all.Count - 1) { throw 'Copied native package lock does not cover all files.' }
        $verifiedHashes.Add('package-manifest.json', [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($lockBytes)).ToLowerInvariant())
    }
    [pscustomobject]@{ Root = $root; Files = @($all.Keys | Sort-Object); Hashes = $verifiedHashes; CorrespondingSourceComplete = $complete; IncompleteComponents = $incomplete; Packages = $expectedPackages.Count }
}
