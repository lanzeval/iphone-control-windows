#requires -Version 7.0
[CmdletBinding()]
param([string]$OutputDirectory = '.tools/customer-runtime/runtime')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'PythonRuntimePackagePolicy.ps1')
$projectRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$stagingRoot = Join-Path $projectRoot '.tools/customer-runtime'
$output = [IO.Path]::GetFullPath((Join-Path $projectRoot $OutputDirectory))
if (-not $output.StartsWith($stagingRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Stage runtime files only under .tools/customer-runtime; use the verified copy function for releases.' }
Assert-PythonRuntimeNoLinks $output
if (Test-Path -LiteralPath $output) {
    if (@(Get-ChildItem -LiteralPath $output -Force).Count -gt 0) { return Get-PythonRuntimePackageInventory $output }
}
$downloads = Join-Path $stagingRoot 'downloads'
Assert-PythonRuntimeNoLinks $downloads
New-Item -ItemType Directory -Path $downloads -Force | Out-Null
$pins = Get-AirPlayPythonPins
foreach ($name in @('python','pillow')) {
    $package = $pins.$name
    $cached = Join-Path $downloads $package.archive
    Assert-PythonRuntimeNoLinks $cached
    if (-not (Test-Path -LiteralPath $cached -PathType Leaf)) {
        $partial = $cached + '.partial'
        Assert-PythonRuntimeNoLinks $partial
        Invoke-WebRequest -Uri $package.url -OutFile $partial
        if ((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ine $package.sha256) { throw 'Downloaded runtime archive failed its pinned SHA-256 check.' }
        # Both resolved paths are inside the checked task staging directory.
        if (-not ([IO.Path]::GetFullPath($partial)).StartsWith($downloads + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid runtime cache path.' }
        Move-Item -LiteralPath $partial -Destination $cached
    }
    if ((Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -ine $package.sha256) { throw 'Cached runtime archive failed its pinned SHA-256 check; inspect it before retrying.' }
}
New-Item -ItemType Directory -Path (Join-Path $output 'vendor') -Force | Out-Null
foreach ($name in @('python','pillow')) {
    $package = $pins.$name
    $cached = Join-Path $downloads $package.archive
    Copy-Item -LiteralPath $cached -Destination (Join-Path $output ('vendor/' + $package.archive))
    $prefix = if ($name -eq 'pillow') { 'Lib/site-packages/' } else { '' }
    $entries = Get-PythonArchiveEntries $cached $prefix
    $archive = [IO.Compression.ZipFile]::OpenRead($cached)
    try {
        foreach ($record in $entries) {
            $target = Join-Path $output $record.path
            New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
            $archiveStream = $archive.GetEntry($record.entry).Open()
            $file = [IO.File]::Open($target, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            try { $archiveStream.CopyTo($file) } finally { $archiveStream.Dispose(); $file.Dispose() }
        }
    } finally { $archive.Dispose() }
}
[IO.File]::WriteAllText((Join-Path $output 'python314._pth'), (Get-AirPlayPythonPathFile), [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText((Join-Path $output 'NOTICE.md'), (Get-AirPlayPythonNotice), [Text.UTF8Encoding]::new($false))
$expected = Get-PythonRuntimeExpectedFiles $output
$records = @($expected.Values | Sort-Object path | Select-Object path,size,sha256)
@{schema=1;pythonVersion=$pins.python.version;pillowVersion=$pins.pillow.version;files=$records} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $output 'runtime-manifest.json') -Encoding utf8
Get-PythonRuntimePackageInventory $output
