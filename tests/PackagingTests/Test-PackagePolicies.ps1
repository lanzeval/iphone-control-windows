#requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $project 'scripts/PublicSourcePolicy.ps1')
. (Join-Path $project 'scripts/AirPlayPackagePolicy.ps1')
$checks = 0
function Check([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message }; $script:checks++ }
function Must-Throw([scriptblock]$Action) {
    $thrown = $false
    try { & $Action | Out-Null } catch { $thrown = $true }
    Check $thrown 'Expected package validation to reject the fixture.'
}
Check (-not (Test-PublicSourceMember 'docs/sale-ready/PRODUCT-LISTING-DRAFT.md')) 'Historical sales drafts must remain local.'
Check (-not (Test-PublicSourceMember 'docs/commercial-readiness.md')) 'Historical commercial planning must remain local.'
foreach ($path in @('scripts/mirroring/airplay_receiver.py', 'native/airplay/phone_pipe.c', 'native/airplay/phone_diagnostics.h', 'native/airplay/uxplay-bridge.patch', 'native/airplay/LICENSE', 'tests/mirroring/test_airplay_receiver.py', 'native/airplay/tests/renderer_boundary.cpp', 'native/airplay/tests/test_renderer_boundary.py', 'native/airplay/tests/test_diagnostics.py', 'native/airplay/tests/auth_regression.c', 'native/airplay/tests/test_auth_regression.py', 'native/airplay/tests/test_pipe.py', 'native/airplay/tests/CMakeLists.txt')) { Check (Test-PublicSourceMember $path) 'Public implementation was excluded.' }
foreach ($path in @('.tools/rea/evidence.json', '.tools/rea-evidence/runtime/trace-3u-connection.js', 'native/airplay/capture.png', 'native/airplay/unknown.c', 'native/airplay/diagnostics/events.jsonl', 'scripts/mirroring/private.py', 'native/airplay/state/pairing.json', 'tests/mirroring/__pycache__/cached.pyc')) { Check (-not (Test-PublicSourceMember $path)) 'Private or unreviewed content was included.' }
$authFixture = 'native/airplay/tests/auth_regression.c'
Check (Test-ApprovedPublicTestLiteral $authFixture 'hardware-address' ('00:' * 5 + '00')) 'Synthetic zero address was not recognized.'
Check (Test-ApprovedPublicTestLiteral $authFixture 'email-address' ('testrealm' + '@' + 'host.com')) 'Public RFC Digest fixture was not recognized.'
Check (-not (Test-ApprovedPublicTestLiteral $authFixture 'hardware-address' ('01:' + '00:' * 4 + '00'))) 'A changed address was incorrectly exempted.'
Check (-not (Test-ApprovedPublicTestLiteral $authFixture 'email-address' ('private' + '@' + 'example.invalid'))) 'An unrelated email was incorrectly exempted.'
Check (-not (Test-ApprovedPublicTestLiteral 'README.md' 'hardware-address' ('00:' * 5 + '00'))) 'A fixture outside its reviewed file was incorrectly exempted.'
Check (-not (Test-ApprovedPublicTestLiteral $authFixture 'additional-private-value' ('testrealm' + '@' + 'host.com'))) 'Additional private-value checks must not be exempted.'
$publicPin = Get-Content -LiteralPath (Join-Path $project 'native/airplay/upstream.json') -Raw | ConvertFrom-Json
Check (Test-PinnedAirPlayArchive $project ('native/airplay/' + $publicPin.source_archive.path)) 'The exact public upstream source did not verify.'
$temporaryRoot = Join-Path $project ('.tools/package-policy-tests/' + [guid]::NewGuid().ToString('N'))
$runtime = Join-Path $temporaryRoot 'runtime'
New-Item -ItemType Directory -Path (Join-Path $runtime 'licenses/UxPlay') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $runtime 'sources') -Force | Out-Null
function Write-Json([string]$Path, $Value) { $Value | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $Path -Encoding utf8 }
function Artifact([string]$Path) {
    $file = Join-Path $runtime $Path
    [pscustomobject]@{ path = $Path; size = (Get-Item -LiteralPath $file).Length; sha256 = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() }
}
[IO.File]::WriteAllText((Join-Path $runtime 'uxplay.exe'), 'synthetic PE fixture only')
[IO.File]::WriteAllText((Join-Path $runtime 'licenses/UxPlay/LICENSE'), 'public upstream attribution')
[IO.File]::WriteAllText((Join-Path $runtime 'README.md'), 'synthetic runtime fixture')
[IO.File]::WriteAllText((Join-Path $runtime 'sources/source.txt'), 'synthetic corresponding source')
[IO.File]::WriteAllText((Join-Path $runtime 'sources/recipe.txt'), 'synthetic build recipe')
$commit = 'a' * 40
Write-Json (Join-Path $runtime 'upstream.json') @{ schema = 1; repository = 'https://github.com/FDH2/UxPlay.git'; commit = $commit }
$manifest = @{ schema = 1; files = @((Artifact 'uxplay.exe')); license_files = @((Artifact 'licenses/UxPlay/LICENSE')); packages = @() }
Write-Json (Join-Path $runtime 'runtime-manifest.json') $manifest
$availability = @{ schema = 1; complete = $false; uxplayCommit = $commit; artifacts = @((Artifact 'sources/source.txt'), (Artifact 'sources/recipe.txt')); components = @(@{ name = 'UxPlay'; version = $commit; complete = $false; sources = @('sources/source.txt'); recipes = @('sources/recipe.txt') }) }
Write-Json (Join-Path $runtime 'source-availability.json') $availability
Check (-not (Get-AirPlayPackageInventory $runtime).CorrespondingSourceComplete) 'Incomplete sources were treated as complete.'
Must-Throw { Get-AirPlayPackageInventory $runtime -RequireCorrespondingSource }
$availability.complete = $true; $availability.components[0].complete = $true
Write-Json (Join-Path $runtime 'source-availability.json') $availability
Check (Get-AirPlayPackageInventory $runtime -RequireCorrespondingSource).CorrespondingSourceComplete 'Complete fixture did not pass.'
$copy = Join-Path $temporaryRoot 'copied'
$result = & (Join-Path $project 'scripts/Copy-AirPlayRuntime.ps1') -SourceDirectory $runtime -DestinationDirectory $copy
Check $result.correspondingSourceComplete 'Copied fixture lost its source inventory.'
$copiedInventory = Get-AirPlayPackageInventory $copy
Check ($copiedInventory.Hashes.Count -eq $copiedInventory.Files.Count) 'Copy-time hashes must cover every file, including the parsed native lock.'
Check ($copiedInventory.Hashes['package-manifest.json'] -ieq (Get-FileHash -LiteralPath (Join-Path $copy 'package-manifest.json') -Algorithm SHA256).Hash) 'The native lock hash does not match the validated snapshot.'
Must-Throw { & (Join-Path $project 'scripts/Copy-AirPlayRuntime.ps1') -SourceDirectory $runtime -DestinationDirectory (Join-Path $runtime 'nested-copy') }
Must-Throw { & (Join-Path $project 'scripts/Copy-AirPlayRuntime.ps1') -SourceDirectory $runtime -DestinationDirectory $copy }
[IO.File]::AppendAllText((Join-Path $copy 'README.md'), 'changed')
Must-Throw { Get-AirPlayPackageInventory $copy }
[IO.File]::WriteAllText((Join-Path $runtime 'licenses/unreviewed.txt'), 'unreviewed text')
Must-Throw { Get-AirPlayPackageInventory $runtime }
Remove-Item -LiteralPath (Join-Path $runtime 'licenses/unreviewed.txt')
[IO.File]::AppendAllText((Join-Path $runtime 'uxplay.exe'), 'tamper')
Must-Throw { Get-AirPlayPackageInventory $runtime }
# Temporary fixtures stay under ignored .tools for inspection; no archive/listener is created.
[pscustomobject]@{ passed = $true; checks = $checks }
