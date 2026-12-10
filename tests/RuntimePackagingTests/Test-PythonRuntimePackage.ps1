#requires -Version 7.0
[CmdletBinding()]
param([string]$RuntimeDirectory = '.tools/customer-runtime/runtime', [switch]$PackageChecksOnly)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $project 'scripts/PythonRuntimePackagePolicy.ps1')
$checks = 0
function Check([bool]$Value, [string]$Reason) { if (-not $Value) { throw $Reason }; $script:checks++ }
function Must-Throw([scriptblock]$Action) {
    $threw = $false
    try { & $Action | Out-Null } catch { $threw = $true }
    Check $threw 'A malformed runtime package was accepted.'
}
$source = [IO.Path]::GetFullPath((Join-Path $project $RuntimeDirectory))
$inventory = Get-PythonRuntimePackageInventory $source
Check ($inventory.UpstreamVerified -and $inventory.PythonVersion -eq '3.14.10' -and $inventory.PillowVersion -eq '13.0.0') 'Pinned runtime did not validate.'
Check ($inventory.Hashes.Count -eq $inventory.Files.Count -and $inventory.Hashes.ContainsKey('runtime-manifest.json')) 'Inventory omitted a copy-time hash, including metadata.'
$pins = Get-AirPlayPythonPins
Check ($inventory.Hashes['vendor/' + $pins.python.archive] -ceq $pins.python.sha256 -and $inventory.Hashes['vendor/' + $pins.pillow.archive] -ceq $pins.pillow.sha256) 'Vendor hashes are not bound to their original pins.'
$fixtures = Join-Path $project ('.tools/customer-runtime/tests/' + [guid]::NewGuid().ToString('N'))
$copy = Join-Path $fixtures 'runtime'
$copied = Copy-PythonRuntimePackage $source $copy
Check ($copied.Files.Count -eq $inventory.Files.Count) 'Copy lost a verified file.'
Must-Throw { Copy-PythonRuntimePackage $source $copy }
Must-Throw { Copy-PythonRuntimePackage $source (Join-Path $source 'nested') }

$pth = Join-Path $copy 'python314._pth'
$original = [IO.File]::ReadAllBytes($pth)
[IO.File]::AppendAllText($pth, "import site`n")
Must-Throw { Get-PythonRuntimePackageInventory $copy }
[IO.File]::WriteAllBytes($pth, $original)

$extra = Join-Path $copy 'session-capture.txt'
[IO.File]::WriteAllText($extra, 'synthetic unwanted session data')
Must-Throw { Get-PythonRuntimePackageInventory $copy }
Remove-Item -LiteralPath $extra

$license = Join-Path $copy 'Lib/site-packages/pillow-13.0.0.dist-info/licenses/LICENSE'
$originalLicense = [IO.File]::ReadAllBytes($license)
[IO.File]::WriteAllText($license, 'removed notice fixture')
Must-Throw { Get-PythonRuntimePackageInventory $copy }
[IO.File]::WriteAllBytes($license, $originalLicense)

$manifestPath = Join-Path $copy 'runtime-manifest.json'
$originalManifest = [IO.File]::ReadAllBytes($manifestPath)
$frozenManifestHash = $copied.Hashes['runtime-manifest.json']
[IO.File]::AppendAllText($manifestPath, "`n")
Check ($frozenManifestHash -ine (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash -and (Get-PythonRuntimePackageInventory $copy).Hashes['runtime-manifest.json'] -ine $frozenManifestHash) 'Inventory did not bind the exact manifest byte snapshot.'
[IO.File]::WriteAllBytes($manifestPath, $originalManifest)
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
$manifest | Add-Member -NotePropertyName owner -NotePropertyValue 'synthetic private metadata'
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding utf8
Must-Throw { Get-PythonRuntimePackageInventory $copy }
[IO.File]::WriteAllBytes($manifestPath, $originalManifest)

$vendor = Join-Path $copy 'vendor/pillow-13.0.0-cp314-cp314-win_amd64.whl'
$originalArchive = [IO.File]::ReadAllBytes($vendor)
[IO.File]::AppendAllText($vendor, 'tamper')
Must-Throw { Get-PythonRuntimePackageInventory $copy }
[IO.File]::WriteAllBytes($vendor, $originalArchive)

function Bad-Zip([string]$FileName, [string]$EntryName, [bool]$Link) {
    $archivePath = Join-Path $fixtures $FileName
    $zip = [IO.Compression.ZipFile]::Open($archivePath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $entry = $zip.CreateEntry($EntryName)
        if ($Link) { $entry.ExternalAttributes = [int]0xA1FF0000 }
        $writer = [IO.StreamWriter]::new($entry.Open())
        try { $writer.Write('synthetic') } finally { $writer.Dispose() }
    } finally { $zip.Dispose() }
    return $archivePath
}
$traversal = Bad-Zip 'traversal.zip' '../outside.txt' $false
Must-Throw { Get-PythonArchiveEntries $traversal }
$link = Bad-Zip 'link.zip' 'linked.txt' $true
Must-Throw { Get-PythonArchiveEntries $link }
Must-Throw { Get-PythonArchiveEntries $traversal '' ('0' * 64) }

Check ((Get-PythonRuntimePackageInventory $copy).UpstreamVerified) 'Restored fixture no longer validates.'
if (-not $PackageChecksOnly) {
    $isolatedProbe = 'import importlib.util,sys; from PIL import Image; import io; b=io.BytesIO(); Image.new("RGB",(2,2),"navy").save(b,"PNG"); assert b.getvalue().startswith(b"\x89PNG"); assert sys.flags.isolated and sys.dont_write_bytecode and sys.flags.no_site; assert importlib.util.find_spec("pip") is None; print("portable runtime isolated PNG check passed")'
    & (Join-Path $copy 'python.exe') -I -B -c $isolatedProbe
    Check ($LASTEXITCODE -eq 0) 'Bundled runtime could not operate in isolation.'
    & (Join-Path $copy 'python.exe') -I -B (Join-Path $project 'tests/mirroring/test_airplay_receiver.py')
    Check ($LASTEXITCODE -eq 0) 'AirPlay helper regressions failed with the portable interpreter.'
}
Check ((Get-PythonRuntimePackageInventory $copy).UpstreamVerified) 'Tests left bytecode or other state in the runtime.'
[pscustomobject]@{passed=$true;checks=$checks;phoneAccess=$false;globalInstall=$false}
