#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$SourceDirectory, [Parameter(Mandatory)][string]$DestinationDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'AirPlayPackagePolicy.ps1')
$inventory = Get-AirPlayPackageInventory $SourceDirectory
$destinationRoot = [IO.Path]::GetFullPath($DestinationDirectory)
if ($destinationRoot -eq $inventory.Root -or $destinationRoot -eq [IO.Path]::GetPathRoot($destinationRoot)) { throw 'The native copy destination is invalid.' }
if ($destinationRoot.StartsWith($inventory.Root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or $inventory.Root.StartsWith($destinationRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Native source and copy destination cannot overlap.' }
$existingAncestor = $destinationRoot
while (-not (Test-Path -LiteralPath $existingAncestor)) { $existingAncestor = Split-Path -Parent $existingAncestor }
$ancestor = Get-Item -LiteralPath $existingAncestor
while ($null -ne $ancestor) {
    if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The native copy destination cannot traverse filesystem links.' }
    $ancestor = $ancestor.Parent
}
if (Test-Path -LiteralPath $destinationRoot) {
    if ((Get-Item -LiteralPath $destinationRoot).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The native copy destination must not be a filesystem link.' }
    if (@(Get-ChildItem -LiteralPath $destinationRoot -Force).Count -gt 0) { throw 'Copy AirPlay to a fresh publish directory, without old runtime files or private caches.' }
}
New-Item -ItemType Directory -Path $destinationRoot -Force | Out-Null
$entries = [Collections.Generic.List[object]]::new()
foreach ($relative in $inventory.Files) {
    if ($relative -ceq 'package-manifest.json') { continue }
    $source = Join-Path $inventory.Root $relative
    $target = Join-Path $destinationRoot $relative
    $before = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
    if ($inventory.Hashes.ContainsKey($relative) -and $inventory.Hashes[$relative] -ine $before) { throw 'A native package file changed after inventory verification.' }
    New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
    Copy-Item -LiteralPath $source -Destination $target
    $after = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
    if ($before -ine $after) { throw 'A native package file changed while being copied.' }
    $entries.Add([pscustomobject]@{ path = $relative; size = (Get-Item -LiteralPath $target).Length; sha256 = $after.ToLowerInvariant() })
}
[ordered]@{ schema = 1; files = $entries.ToArray() } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $destinationRoot 'package-manifest.json') -Encoding utf8
$copied = Get-AirPlayPackageInventory $destinationRoot
[pscustomobject]@{ files = $copied.Files.Count; correspondingSourceComplete = $copied.CorrespondingSourceComplete; incompleteComponents = $copied.IncompleteComponents }
