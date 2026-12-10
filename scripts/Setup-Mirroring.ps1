#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$PythonExecutable,
    [switch]$PrepareDeviceSupport
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$helperDirectory = Join-Path $PSScriptRoot 'mirroring'
$requirements = Join-Path $helperDirectory 'requirements.txt'
if (-not (Test-Path -LiteralPath $requirements -PathType Leaf)) { throw 'The mirroring helper requirements are missing. Keep the complete source or release package together.' }
$localApplicationData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
if ([string]::IsNullOrWhiteSpace($localApplicationData) -or -not [IO.Path]::IsPathFullyQualified($localApplicationData)) {
    throw 'The Windows user data directory is unavailable. Run setup as the Windows user who will run iPhone Control.'
}
$userDataRoot = Join-Path $localApplicationData 'IPhoneControl'
$runtimeRoot = [IO.Path]::GetFullPath((Join-Path $userDataRoot 'runtimes/mirroring'))
$stateRoot = [IO.Path]::GetFullPath((Join-Path $userDataRoot 'mirroring'))
$venvDirectory = Join-Path $runtimeRoot 'venv'
$venvPython = Join-Path $venvDirectory 'Scripts/python.exe'

function Assert-NoLink([string]$Path) {
    $current = [IO.Path]::GetFullPath($Path)
    while ($current) {
        $entry = Get-Item -LiteralPath $current -Force -ErrorAction SilentlyContinue
        if ($entry -and ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Mirroring setup does not use filesystem links for its runtime files.' }
        $current = [IO.Path]::GetDirectoryName($current)
    }
}

foreach ($path in @($helperDirectory, $requirements, $runtimeRoot, $stateRoot, $venvDirectory, $venvPython)) { Assert-NoLink $path }
foreach ($line in Get-Content -LiteralPath $requirements) {
    if ($line.Trim() -eq '' -or $line.TrimStart().StartsWith('#')) { continue }
    if ($line -notmatch '^[A-Za-z0-9][A-Za-z0-9_.-]*(?:\[[A-Za-z0-9_,.-]+\])?==[0-9][A-Za-z0-9_.+!-]*\s*$') {
        throw 'Mirroring requirements must use exact package versions without URLs or pip options.'
    }
}

if (-not (Test-Path -LiteralPath $venvPython -PathType Leaf)) {
    if (Test-Path -LiteralPath $venvDirectory) { throw 'An incomplete mirroring environment exists. Inspect or rename that local venv folder before retrying.' }
    $candidates = [Collections.Generic.List[object]]::new()
    if ($PythonExecutable) {
        $candidates.Add([pscustomobject]@{ executable = $PythonExecutable; prefix = @() })
    } else {
        $launcher = Get-Command py -ErrorAction SilentlyContinue
        if ($launcher) {
            $candidates.Add([pscustomobject]@{ executable = $launcher.Source; prefix = @('-3.12') })
            $candidates.Add([pscustomobject]@{ executable = $launcher.Source; prefix = @('-3') })
        }
        $pythonCommand = Get-Command python -ErrorAction SilentlyContinue
        if ($pythonCommand) { $candidates.Add([pscustomobject]@{ executable = $pythonCommand.Source; prefix = @() }) }
    }
    $selected = $null
    $probe = 'import struct,sys; raise SystemExit(0 if sys.version_info >= (3,12) and struct.calcsize("P")==8 else 1)'
    foreach ($candidate in $candidates) {
        try {
            & $candidate.executable @($candidate.prefix) -I -c $probe 2>$null
            if ($LASTEXITCODE -eq 0) { $selected = $candidate; break }
        } catch { }
    }
    if (-not $selected) { throw 'Install 64-bit Python 3.12 or newer, or pass -PythonExecutable with its executable path. Python 3.12 is the tested version.' }
    New-Item -ItemType Directory -Path $runtimeRoot -Force | Out-Null
    & $selected.executable @($selected.prefix) -I -m venv $venvDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Creating the local Python environment failed.' }
}

$environmentProbe = 'import pathlib,struct,sys; expected=pathlib.Path(sys.argv[1]).resolve(); ok=sys.version_info >= (3,12) and struct.calcsize("P")==8 and pathlib.Path(sys.prefix).resolve()==expected and sys.prefix!=sys.base_prefix; raise SystemExit(0 if ok else 1)'
& $venvPython -I -c $environmentProbe $venvDirectory
if ($LASTEXITCODE -ne 0) { throw 'The mirroring interpreter is not the expected local 64-bit Python virtual environment.' }
& $venvPython -I -m pip --isolated --disable-pip-version-check install --require-virtualenv --no-input --index-url https://pypi.org/simple --requirement $requirements
if ($LASTEXITCODE -ne 0) { throw 'Installing the pinned mirroring dependencies failed.' }
& $venvPython -I -m pip --isolated --disable-pip-version-check check
if ($LASTEXITCODE -ne 0) { throw 'The mirroring dependency consistency check failed.' }
Write-Output 'The current Windows user mirroring environment is ready. No device support was mounted by dependency setup.'

if ($PrepareDeviceSupport) {
    $supportScript = Join-Path $helperDirectory 'prepare_support.py'
    if (-not (Test-Path -LiteralPath $supportScript -PathType Leaf)) { throw 'The explicit device-support preparation script is missing.' }
    Assert-NoLink $supportScript
    Write-Output 'Preparing developer display support explicitly: verifies pinned Apple image components and requests device-specific signing from Apple over verified HTTPS when needed.'
    & $venvPython -I $supportScript --install --state-dir $stateRoot
    if ($LASTEXITCODE -ne 0) { throw 'Developer display support preparation did not complete. See the sanitized status code above.' }
}
