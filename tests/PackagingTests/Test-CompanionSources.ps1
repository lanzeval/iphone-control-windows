#requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $root 'scripts/CompanionSourcePackage.ps1')
$temporaryRoot = Join-Path $root ('.tools/companion-source-tests/' + [guid]::NewGuid().ToString('N'))
$source = Join-Path $temporaryRoot 'publish'
$relative = 'airplay-runtime/sources/fixture~1.0.tar.gz'
$file = Join-Path $source $relative
New-Item -ItemType Directory -Path (Split-Path -Parent $file) -Force | Out-Null
[IO.File]::WriteAllText($file, 'Synthetic source archive fixture, never a runtime component.')
$hashes = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$hashes.Add($relative, (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash)
$archivePath = Join-Path $temporaryRoot 'sources.zip'
$result = New-VerifiedCompanionSourceZip -SourceRoot $source -RelativePaths @($relative) -ReviewedHashes $hashes -DestinationZip $archivePath -Version '0.4.0'
if ($result.sourceFiles -ne 1 -or $result.archiveFiles -ne 3 -or $result.sha256 -cnotmatch '^[0-9a-f]{64}$') { throw 'Source companion metadata is incomplete.' }
$archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
try {
    $reader = [IO.StreamReader]::new($archive.GetEntry('CORRESPONDING-SOURCE-MANIFEST.json').Open())
    try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    if ($manifest.files[0].path -cne $relative -or $manifest.files[0].sha256 -ine $hashes[$relative]) { throw 'Companion manifest lost its source binding.' }
    $reader = [IO.StreamReader]::new($archive.GetEntry('READ-SOURCES.md').Open())
    try { $notice = $reader.ReadToEnd() } finally { $reader.Dispose() }
    if ($notice -notmatch 'alongside' -or $notice -notmatch 'no extra charge' -or $notice.Contains($root)) { throw 'Source delivery notice is misleading or private.' }
} finally { $archive.Dispose() }
$checks = 3
function MustReject([scriptblock]$Action) {
    $rejected = $false
    try { & $Action | Out-Null } catch { $rejected = $true }
    if (-not $rejected) { throw 'An invalid source bundle was accepted.' }
    $script:checks++
}
foreach ($bad in @('airplay-runtime/sources/../private.txt', 'airplay-runtime/sources//double.txt', 'airplay-runtime/uxplay.exe', '/airplay-runtime/sources/root.txt')) {
    MustReject { New-VerifiedCompanionSourceZip -SourceRoot $source -RelativePaths @($bad) -ReviewedHashes $hashes -DestinationZip (Join-Path $temporaryRoot 'invalid.zip') -Version '0.4.0' }
}
MustReject { New-VerifiedCompanionSourceZip -SourceRoot $source -RelativePaths @($relative,$relative) -ReviewedHashes $hashes -DestinationZip (Join-Path $temporaryRoot 'duplicate.zip') -Version '0.4.0' }
MustReject { New-VerifiedCompanionSourceZip -SourceRoot $source -RelativePaths @('airplay-runtime/sources/unreviewed.txt') -ReviewedHashes $hashes -DestinationZip (Join-Path $temporaryRoot 'unreviewed.zip') -Version '0.4.0' }
MustReject { New-VerifiedCompanionSourceZip -SourceRoot $source -RelativePaths @($relative) -ReviewedHashes $hashes -DestinationZip $archivePath -Version '0.4.0' }
[IO.File]::AppendAllText($file, 'changed after the privacy review')
MustReject { New-VerifiedCompanionSourceZip -SourceRoot $source -RelativePaths @($relative) -ReviewedHashes $hashes -DestinationZip (Join-Path $temporaryRoot 'changed.zip') -Version '0.4.0' }
[pscustomobject]@{ passed = $true; checks = $checks }
