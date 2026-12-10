#requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $root 'scripts/NativeSourcePrivacyPolicy.ps1')
$temporaryRoot = Join-Path $root ('.tools/native-source-privacy-tests/' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path (Join-Path $temporaryRoot 'sources') -Force | Out-Null
$hashes = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$sourcePath = 'sources/msys2/fixture-1~1.src.tar.zst'
$sourceHash = 'a' * 64
$signatureHash = 'b' * 64
$hashes.Add($sourcePath,$sourceHash)
$hashes.Add($sourcePath + '.sig',$signatureHash)
$inventory = [pscustomobject]@{ Hashes=$hashes }
$reportPath = Join-Path $temporaryRoot 'sources/source-acquisition.json'
$report = @{ schema=1; archives=@(@{ path=$sourcePath; sha256=$sourceHash; url='https://repo.msys2.org/mingw/sources/fixture-1~1.src.tar.zst'; signature_path=$sourcePath+'.sig'; signature_sha256=$signatureHash }); cargo=@() }
function Write-Report {
    $report | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath $reportPath -Encoding utf8
    $script:digest = (Get-FileHash -LiteralPath $reportPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $hashes['sources/source-acquisition.json'] = $script:digest
}
$pin = Join-Path $root 'native/airplay/upstream.json'
$checks = 0
function Check([bool]$Condition) { if (-not $Condition) { throw 'Native source privacy boundary failed.' }; $script:checks++ }
function MustReject([scriptblock]$Action) { $rejected=$false; try { & $Action | Out-Null } catch { $rejected=$true }; Check $rejected }
Write-Report
$allowed = Get-ReviewedNativeArchiveHashes $temporaryRoot $inventory $pin $digest
Check ($allowed.Count -eq 1 -and $allowed[$sourcePath] -ceq $sourceHash)
Check ((Get-ReviewedNativeArchiveHashes $temporaryRoot $inventory $pin '').Count -eq 0)
MustReject { Get-ReviewedNativeArchiveHashes $temporaryRoot $inventory $pin ('c' * 64) }
$hashes[$sourcePath] = 'c' * 64
MustReject { Get-ReviewedNativeArchiveHashes $temporaryRoot $inventory $pin $digest }
$sshHash = 'dbaf4b60ccbcef6aa5d6385d8d1965d4f483999b9ced1d5a2afbf719028b3d1e'
Check (Test-ReviewedNativePrivacyMatch 'airplay-runtime/libssh.dll' $sshHash 'provider-token')
Check (Test-ReviewedNativePrivacyMatch 'airplay-runtime/libssh.dll' $sshHash 'private-key-material')
Check (-not (Test-ReviewedNativePrivacyMatch 'airplay-runtime/libssh.dll' ('0' * 64) 'provider-token'))
Check (-not (Test-ReviewedNativePrivacyMatch 'airplay-runtime/other.dll' $sshHash 'provider-token'))
Check (-not (Test-ReviewedNativePrivacyMatch 'airplay-runtime/libssh.dll' $sshHash 'personal-filesystem-path'))
Check (-not (Test-ReviewedNativePrivacyMatch 'airplay-runtime/libssh.dll' $sshHash 'additional-private-value'))
Check (-not (Test-ReviewedNativePrivacyMatch 'airplay-runtime/libssh.dll' $sshHash 'local-build-root'))
Check (-not (Test-ReviewedNativePrivacyMatch 'airplay-runtime/libssh.dll' $sshHash 'bluetooth-device-identifier'))
$hashes[$sourcePath] = $sourceHash
$report.archives[0].url = 'https://example.invalid/fixture.src.tar.zst'; Write-Report
MustReject { Get-ReviewedNativeArchiveHashes $temporaryRoot $inventory $pin $digest }
$report.archives[0].url = 'https://repo.msys2.org/mingw/sources/fixture-1~1.src.tar.zst'; Write-Report
$report.archives[0].path = 'sources/local-created.zip'; Write-Report
MustReject { Get-ReviewedNativeArchiveHashes $temporaryRoot $inventory $pin $digest }
[IO.File]::AppendAllText($reportPath,' ')
MustReject { Get-ReviewedNativeArchiveHashes $temporaryRoot $inventory $pin $digest }
[pscustomobject]@{ passed=$true; checks=$checks }
