# Hash-bound classification, not a substitute for signature/source acquisition
# review. The caller supplies the digest of the acquisition report it reviewed.
function Get-ReviewedNativeArchiveHashes {
    [CmdletBinding()]
    param([string]$RuntimeDirectory, $Inventory, [string]$UpstreamMetadataPath, [string]$AcquisitionReviewSha256)
    $allowed = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $pin = Get-Content -LiteralPath $UpstreamMetadataPath -Raw | ConvertFrom-Json
    $upstreamPath = 'sources/' + [IO.Path]::GetFileName([string]$pin.source_archive.path)
    if ($Inventory.Hashes.ContainsKey($upstreamPath) -and $Inventory.Hashes[$upstreamPath] -ceq $pin.source_archive.sha256) {
        $allowed.Add($upstreamPath, [string]$pin.source_archive.sha256)
    }
    if ([string]::IsNullOrWhiteSpace($AcquisitionReviewSha256)) { return ,$allowed }
    if ($AcquisitionReviewSha256 -cnotmatch '^[0-9a-f]{64}$') { throw 'Invalid native source review digest.' }
    $reportPath = 'sources/source-acquisition.json'
    if (-not $Inventory.Hashes.ContainsKey($reportPath) -or $Inventory.Hashes[$reportPath] -cne $AcquisitionReviewSha256) { throw 'Native acquisition report differs from the reviewed digest.' }
    $bytes = [IO.File]::ReadAllBytes((Join-Path $RuntimeDirectory $reportPath))
    if ($bytes.Length -gt 8MB -or [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant() -cne $AcquisitionReviewSha256) { throw 'Native acquisition report changed after review.' }
    $report = [Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xFEFF) | ConvertFrom-Json
    if ($report.schema -ne 1) { throw 'Unknown native acquisition report schema.' }
    foreach ($record in @($report.archives) + @($report.cargo)) {
        $path = [string]$record.path
        $hash = [string]$record.sha256
        if ($path -cmatch '^sources/msys2/[A-Za-z0-9_.+~-]+\.src\.tar\.zst$') {
            $expectedUrl = 'https://repo.msys2.org/mingw/sources/' + [IO.Path]::GetFileName($path)
            if ([string]$record.url -cne $expectedUrl -or [string]$record.signature_path -cne ($path + '.sig') -or
                -not $Inventory.Hashes.ContainsKey([string]$record.signature_path) -or
                $Inventory.Hashes[[string]$record.signature_path] -cne [string]$record.signature_sha256) { throw 'Native source signature provenance is missing or inconsistent.' }
        } elseif ($path -cmatch '^sources/cargo/[A-Za-z0-9_.+-]+\.crate$') {
            if ([string]$record.url -cnotmatch '^https://static\.crates\.io/crates/[A-Za-z0-9_-]+/[A-Za-z0-9_.+-]+\.crate$' -or
                [IO.Path]::GetFileName(([uri]$record.url).AbsolutePath) -cne [IO.Path]::GetFileName($path) -or @($record.lockfiles).Count -eq 0) { throw 'Rust source provenance is missing or inconsistent.' }
        } else { throw 'Native archive review includes an unexpected source path.' }
        if ($hash -cnotmatch '^[0-9a-f]{64}$' -or -not $Inventory.Hashes.ContainsKey($path) -or $Inventory.Hashes[$path] -cne $hash -or $allowed.ContainsKey($path)) { throw 'Native archive hashes differ from the reviewed acquisition report.' }
        $allowed.Add($path, $hash)
    }
    return ,$allowed
}

function Get-LocalNativeBridgeText {
    param([Parameter(Mandatory)][byte[]]$Bytes)
    $expectedNames = @('phone_pipe.c','phone_pipe.h','phone_diagnostics.h','uxplay-bridge.patch','upstream.json','Build.ps1','stage_runtime.py','LICENSE','README.md',
        'tests/CMakeLists.txt','tests/phone_pipe_test.c','tests/test_pipe.py','tests/renderer_boundary.cpp','tests/test_renderer_boundary.py','tests/test_diagnostics.py','tests/auth_regression.c','tests/test_auth_regression.py')
    $expected = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($name in $expectedNames) { [void]$expected.Add($name) }
    $snapshot = [IO.MemoryStream]::new($Bytes, $false)
    $archive = [IO.Compression.ZipArchive]::new($snapshot, [IO.Compression.ZipArchiveMode]::Read, $false)
    try {
        if ($archive.Entries.Count -ne $expected.Count) { throw 'The local native bridge source archive has unexpected members.' }
        foreach ($entry in $archive.Entries) {
            if (-not $expected.Remove($entry.FullName) -or $entry.Length -gt 2MB -or (($entry.ExternalAttributes -shr 16) -band 0xF000) -eq 0xA000) { throw 'The local native source archive contains an unsafe or unknown entry.' }
            $stream = $entry.Open()
            $reader = [IO.StreamReader]::new($stream, [Text.Encoding]::UTF8, $true)
            try { $text = $reader.ReadToEnd() } finally { $reader.Dispose(); $stream.Dispose() }
            if ($text.Contains([char]0)) { throw 'Unexpected binary data in the local native bridge source.' }
            $text
        }
    } finally { $archive.Dispose(); $snapshot.Dispose() }
}

# Reviewed unchanged upstream bytes only. Every DLL below was independently
# extracted from its trusted-signature-verified MSYS2 package. Updating a DLL
# invalidates the exception and requires fresh source attribution, not a new
# blanket allowlist. Extra private values and local build roots are never exempt.
function Test-ReviewedNativePrivacyMatch {
    param([string]$Relative, [string]$Sha256, [string]$Rule)
    $reviewed = @{
        # The public home crate URL in this exact acquisition report resembles
        # a filesystem path to the scanner; it is bound to a Cargo.lock checksum.
        'airplay-runtime/sources/source-acquisition.json' = @('4d84dda0cbba825e03cb0c2aa1c507129f27f4951dc653f69114a6a3fd79f599', @('personal-filesystem-path'))
        # MSYS2 libdovi 3.4.0-1, rav1e 0.8.1-1 and librsvg 2.63.4-1
        # contain public upstream CI Cargo-registry source paths.
        'airplay-runtime/libdovi.dll' = @('75988509f0d2166e2060ed548913bd7b34556bc16b3f9a02469de1dd2347a7fb', @('personal-filesystem-path'))
        'airplay-runtime/librav1e.dll' = @('bc549e2178589f371469d1bd23544859ff118e48218eae2bfca7126654988779', @('personal-filesystem-path'))
        'airplay-runtime/librsvg-2-2.dll' = @('4fe1479c791a604fc184edc5b2e0c9d8dcd790bccfa326d3fa85fa2ec838a1ed', @('personal-filesystem-path'))
        # All 12 PEM blocks byte-match public fixed self-test constants in
        # gnutls-3.8.13/lib/crypto-selftests-pk.c (lines 44 through 259).
        'airplay-runtime/libgnutls-30.dll' = @('f7f05c96572506c81f2ffa89b518234afa4af2603aad8903db257a4f1e97e9e6', @('private-key-material'))
        # libssh 0.12.2: PEM parser labels in include/libssh/pki_priv.h and
        # OpenSSH security-key algorithm names in src/pki.c and src/kex.c.
        'airplay-runtime/libssh.dll' = @('dbaf4b60ccbcef6aa5d6385d8d1965d4f483999b9ced1d5a2afbf719028b3d1e', @('private-key-material', 'provider-token'))
    }
    if (-not $reviewed.ContainsKey($Relative)) { return $false }
    $record = $reviewed[$Relative]
    return $Relative -cin $reviewed.Keys -and $Sha256.ToLowerInvariant() -ceq $record[0] -and $Rule -cin $record[1]
}
