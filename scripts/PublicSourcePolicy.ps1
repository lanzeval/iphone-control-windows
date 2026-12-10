# Shared allowlist for source export and its independent privacy recheck.
function Test-ApprovedPublicTestLiteral([string]$Relative, [string]$Rule, [string]$Value) {
    # Exact synthetic fixtures only. Other identifiers in the same file still fail.
    # The Digest example is the public RFC 2617 section 3.5 test vector.
    if ($Relative -cne 'native/airplay/tests/auth_regression.c') { return $false }
    return ($Rule -ceq 'hardware-address' -and $Value -ceq ('00:' * 5 + '00')) -or
        ($Rule -ceq 'email-address' -and $Value -ceq ('testrealm' + '@' + 'host.com'))
}

function Test-PublicSourceMember([string]$Relative) {
    if ($Relative -eq 'docs/commercial-readiness.md' -or $Relative.StartsWith('docs/sale-ready/', [StringComparison]::OrdinalIgnoreCase)) { return $false }
    $parts = $Relative.Replace('\', '/').Split('/')
    $blocked = @('.git', '.tools', 'bin', 'obj', 'output', 'diagnostics', 'logs', 'screenshots', 'recordings', 'captures', 'artifacts', '.vs', '.vscode', '.idea', '__pycache__', '.pytest_cache', '.venv', 'venv', 'developer-image', 'state', 'tmp')
    if (@($parts | Where-Object { $_ -in $blocked }).Count -gt 0) { return $false }
    $name = $parts[-1]
    if ($name -like '.env*' -or $name -match '(?i)\.(?:local|secrets)\.') { return $false }
    if ($Relative.StartsWith('native/', [StringComparison]::Ordinal)) {
        return $Relative -cmatch '^native/airplay/(?:phone_pipe\.[ch]|phone_diagnostics\.h|uxplay-bridge\.patch|LICENSE|README\.md|Build\.ps1|(?:stage_runtime|gather_sources|gather_rust_sources|stage_sources|restore_cargo_vendor)\.py|upstream\.json|source-availability\.json|tests/(?:phone_pipe_test\.c|renderer_boundary\.cpp|auth_regression\.c|test_pipe\.py|test_renderer_boundary\.py|test_diagnostics\.py|test_auth_regression\.py|test_source_bundle\.py|test_rust_sources\.py|CMakeLists\.txt)|upstream/UxPlay-[0-9a-f]{40}\.tar\.gz)$'
    }
    if ($Relative.StartsWith('scripts/mirroring/', [StringComparison]::Ordinal)) {
        return $parts.Count -eq 3 -and $name -cin @('receiver.py', 'airplay_receiver.py', 'prepare_support.py', 'requirements.txt', 'COPYING', 'NOTICE.md')
    }
    if ($Relative -cmatch '^tests/mirroring/[A-Za-z0-9_-]+\.py$' -or $Relative -ceq 'tests/IPhoneControl.SetupTests/Test-ConfigParsers.py') { return $true }
    if ($parts.Count -eq 1 -and $name -in @('.gitignore', '.gitattributes', '.editorconfig', 'LICENSE')) { return $true }
    return [IO.Path]::GetExtension($name) -in @('.cs', '.csproj', '.props', '.targets', '.manifest', '.md', '.json', '.sln', '.slnx', '.yml', '.yaml', '.ps1', '.cmd', '.txt')
}

function Test-PinnedAirPlayArchive([string]$SourceRoot, [string]$Relative) {
    if ($Relative -cnotmatch '^native/airplay/upstream/UxPlay-([0-9a-f]{40})\.tar\.gz$') { return $false }
    $commit = $Matches[1]
    $metadataPath = Join-Path $SourceRoot 'native/airplay/upstream.json'
    $metadata = Get-Content -LiteralPath $metadataPath -Raw | ConvertFrom-Json
    if ($metadata.schema -ne 1 -or $metadata.repository -cne 'https://github.com/FDH2/UxPlay.git' -or $metadata.commit -cne $commit) { throw 'Pinned native-source provenance does not match the public upstream.' }
    if ($metadata.PSObject.Properties.Name -notcontains 'source_archive') { throw 'Pinned native-source archive metadata is missing.' }
    $archive = $metadata.source_archive
    if ($archive.path -cne ('upstream/UxPlay-' + $commit + '.tar.gz') -or $archive.sha256 -cnotmatch '^[0-9a-f]{64}$') { throw 'Pinned native-source archive metadata is invalid.' }
    if ($archive.url -cne ('https://codeload.github.com/FDH2/UxPlay/tar.gz/' + $commit)) { throw 'Pinned native-source archive URL does not identify the exact reviewed upstream commit.' }
    $file = Get-Item -LiteralPath (Join-Path $SourceRoot $Relative)
    if ($file.Length -gt 20MB -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Pinned native-source archive is invalid.' }
    if ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ine $archive.sha256) { throw 'Pinned native-source archive failed SHA-256 verification.' }
    return $true
}
