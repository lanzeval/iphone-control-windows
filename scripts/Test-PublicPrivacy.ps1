#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SourceDirectory,
    [string[]]$ExtraForbiddenValues = @()
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'PublicSourcePolicy.ps1')

$sourceRoot = [IO.Path]::GetFullPath($SourceDirectory)
if (-not (Test-Path -LiteralPath $sourceRoot -PathType Container)) { throw 'The exported source directory does not exist.' }
if ((Get-Item -LiteralPath $sourceRoot).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The exported source root must not be a filesystem link.' }
$manifestPath = Join-Path $sourceRoot 'SOURCE-MANIFEST.json'
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw 'Scan an exported source folder containing SOURCE-MANIFEST.json, not the working directory.'
}
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($manifest.formatVersion -ne 1 -or $manifest.project -ne 'iPhone Control') { throw 'Unrecognized export manifest.' }
if (@($manifest.PSObject.Properties.Name | Where-Object { $_ -notin @('formatVersion', 'project', 'version', 'files') }).Count -gt 0) { throw 'Unexpected metadata in export manifest.' }
if ($manifest.PSObject.Properties.Name -contains 'version' -and $manifest.version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid export version.' }

$rules = [ordered]@{
    'personal-filesystem-path' = '(?i)(?:[A-Z]:[\\/]+Users[\\/]+[^\s"''<>\\/]+|/(?:Users|home)/[^\s"''<>/]+)'
    'bluetooth-device-identifier' = '(?i)(?:BTH(?:LE|ENUM|LEDEVICE)?[\\#]+(?:DEV_|\{)|USB[\\#]+VID_[0-9A-F]{4})'
    'hardware-address' = '(?i)(?<![0-9A-F])(?:[0-9A-F]{2}[:-]){5}[0-9A-F]{2}(?![0-9A-F])'
    'email-address' = '(?i)(?<![\w.+-])[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}(?![\w.-])'
    'private-key-material' = '-----BEGIN (?:RSA |EC |OPENSSH |DSA )?PRIVATE KEY-----'
    'provider-token' = '(?i)\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|sk-(?:proj-)?[A-Za-z0-9_-]{20,}|AKIA[0-9A-Z]{16})\b'
    'literal-credential-assignment' = '(?i)\b(?:api[_-]?key|access[_-]?token|client[_-]?secret|password)\s*[:=]\s*["''][^"''\r\n]{12,}["'']'
    'literal-device-identity' = '(?i)["''](?:ComputerName|DeviceId|SerialNumber|IMEI)["'']\s*:\s*["''][^"''\r\n]+["'']'
    'long-numeric-device-record' = '(?<![\w])\d{15}(?![\w])'
}
$blockedSegments = @('.git', '.tools', 'bin', 'obj', 'output', 'diagnostics', 'logs', 'screenshots', 'recordings', 'captures', 'artifacts', '.vs', '.vscode', '.idea', '__pycache__', '.pytest_cache', '.venv', 'venv', 'developer-image', 'state', 'tmp')
$allowedExtensions = @('.cs', '.csproj', '.props', '.targets', '.manifest', '.md', '.json', '.sln', '.slnx', '.yml', '.yaml', '.ps1', '.cmd', '.txt')
$allowedRootNames = @('.gitignore', '.gitattributes', '.editorconfig', 'LICENSE')
$findings = [Collections.Generic.List[object]]::new()
$files = @(Get-ChildItem -LiteralPath $sourceRoot -File -Recurse -Force)
if (@(Get-ChildItem -LiteralPath $sourceRoot -Directory -Recurse -Force | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count -gt 0) {
    throw 'The exported source tree contains a filesystem link.'
}
$expected = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
foreach ($entry in $manifest.files) {
    if (@($entry.PSObject.Properties.Name | Where-Object { $_ -notin @('path', 'bytes', 'sha256') }).Count -gt 0) { throw 'Unexpected file metadata in export manifest.' }
    $relative = [string]$entry.path
    if ([IO.Path]::IsPathRooted($relative) -or $relative.Contains('\') -or $relative.Split('/') -contains '..' -or $expected.ContainsKey($relative)) {
        throw 'The export manifest contains an invalid or duplicate member path.'
    }
    $expected.Add($relative, $entry)
}

foreach ($file in $files) {
    $relative = [IO.Path]::GetRelativePath($sourceRoot, $file.FullName).Replace('\', '/')
    if ($relative -eq 'SOURCE-MANIFEST.json') { continue }
    $segments = $relative.Split('/')
    $isBlocked = @($segments | Where-Object { $_ -in $blockedSegments }).Count -gt 0
    if (-not (Test-PublicSourceMember $relative)) {
        $findings.Add([pscustomobject]@{ path = $relative; rule = 'excluded-file-kind' })
        continue
    }
    if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        $findings.Add([pscustomobject]@{ path = $relative; rule = 'filesystem-link' })
        continue
    }
    if (-not $expected.ContainsKey($relative)) {
        $findings.Add([pscustomobject]@{ path = $relative; rule = 'not-in-manifest' })
        continue
    }
    if ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $expected[$relative].sha256 -or $file.Length -ne $expected[$relative].bytes) {
        $findings.Add([pscustomobject]@{ path = $relative; rule = 'manifest-mismatch' })
    }
    if ($relative -cmatch '^native/airplay/upstream/UxPlay-[0-9a-f]{40}\.tar\.gz$') {
        # An exact immutable public upstream archive keeps all original attribution.
        # Its bytes are authenticated, not rewritten to satisfy personal-data regexes.
        [void](Test-PinnedAirPlayArchive $sourceRoot $relative)
        continue
    }
    if ($file.Length -gt 2MB) {
        $findings.Add([pscustomobject]@{ path = $relative; rule = 'unexpected-large-source-file' })
        continue
    }
    $content = [IO.File]::ReadAllText($file.FullName)
    if ($content.Contains([char]0)) {
        $findings.Add([pscustomobject]@{ path = $relative; rule = 'binary-content' })
        continue
    }
    foreach ($rule in $rules.GetEnumerator()) {
        $unapprovedMatches = @([regex]::Matches($content, $rule.Value) | Where-Object { -not (Test-ApprovedPublicTestLiteral $relative $rule.Key $_.Value) })
        if ($unapprovedMatches.Count -gt 0) { $findings.Add([pscustomobject]@{ path = $relative; rule = $rule.Key }) }
        if ([regex]::IsMatch($relative, $rule.Value)) { $findings.Add([pscustomobject]@{ path = '[redacted filename]'; rule = $rule.Key }) }
    }
    foreach ($value in $ExtraForbiddenValues) {
        if (-not [string]::IsNullOrWhiteSpace($value) -and ($content.Contains($value, [StringComparison]::OrdinalIgnoreCase) -or $relative.Contains($value, [StringComparison]::OrdinalIgnoreCase))) {
            $findingPath = if ($relative.Contains($value, [StringComparison]::OrdinalIgnoreCase)) { '[redacted filename]' } else { $relative }
            $findings.Add([pscustomobject]@{ path = $findingPath; rule = 'additional-private-value' })
            break
        }
    }
}
foreach ($relative in $expected.Keys) {
    $resolved = [IO.Path]::GetFullPath((Join-Path $sourceRoot $relative))
    if (-not $resolved.StartsWith($sourceRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath $resolved -PathType Leaf)) {
        $findings.Add([pscustomobject]@{ path = $relative; rule = 'missing-or-outside-source-root' })
    }
}
if ($findings.Count -gt 0) {
    # Never print a matched secret, identifier, or full personal path.
    foreach ($finding in $findings) { Write-Warning ("{0}: {1}" -f $finding.path, $finding.rule) }
    throw ("Public-source privacy check failed with {0} finding(s). No matched values were printed." -f $findings.Count)
}
[pscustomobject]@{ passed = $true; scannedFiles = $expected.Count; findings = 0 }
