# SPDX-License-Identifier: GPL-3.0-or-later
[CmdletBinding()]
param([string]$Python = 'python', [switch]$SkipDependencyInstall)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$toolsRoot = Join-Path $root '.tools/airplay'
$upstream = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'upstream.json') | ConvertFrom-Json
$source = Join-Path $toolsRoot 'UxPlay'
$msys = Join-Path $toolsRoot 'msys64'
New-Item -ItemType Directory -Force -Path (Join-Path $toolsRoot 'downloads') | Out-Null
if (-not (Test-Path -LiteralPath (Join-Path $msys 'usr/bin/bash.exe'))) {
    $archive = Join-Path $toolsRoot 'downloads/msys2-base-x86_64-20260927.tar.xz'
    if (-not (Test-Path -LiteralPath $archive)) { Invoke-WebRequest -Uri $upstream.msys2_base_url -OutFile $archive }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $upstream.msys2_base_sha256) {
        throw 'The portable MSYS2 archive failed SHA-256 verification.'
    }
    & tar -xf $archive -C $toolsRoot
    if ($LASTEXITCODE -ne 0) { throw 'Portable MSYS2 extraction failed.' }
}
$oldPath = $env:PATH
$oldMsystem = $env:MSYSTEM
$oldChere = $env:CHERE_INVOKING
try {
    $env:MSYSTEM = 'UCRT64'; $env:CHERE_INVOKING = '1'
    if (-not $SkipDependencyInstall) {
        & (Join-Path $msys 'usr/bin/bash.exe') --login -lc 'pacman -Sy --needed --noconfirm mingw-w64-ucrt-x86_64-gcc mingw-w64-ucrt-x86_64-cmake mingw-w64-ucrt-x86_64-ninja mingw-w64-ucrt-x86_64-pkgconf mingw-w64-ucrt-x86_64-openssl mingw-w64-ucrt-x86_64-libplist mingw-w64-ucrt-x86_64-gstreamer mingw-w64-ucrt-x86_64-gst-plugins-base mingw-w64-ucrt-x86_64-gst-libav mingw-w64-ucrt-x86_64-gst-plugins-good mingw-w64-ucrt-x86_64-gst-plugins-bad'
        if ($LASTEXITCODE -ne 0) { throw 'Portable dependency installation failed.' }
    }
    if (-not (Test-Path -LiteralPath (Join-Path $source '.git'))) {
        & git clone --no-checkout $upstream.repository $source
        if ($LASTEXITCODE -ne 0) { throw 'UxPlay source download failed.' }
        & git -C $source checkout --detach $upstream.commit
        if ($LASTEXITCODE -ne 0) { throw 'Pinned UxPlay checkout failed.' }
    }
    if ((& git -C $source rev-parse HEAD).Trim() -ne $upstream.commit) { throw 'UxPlay checkout does not match the audited upstream commit.' }
    $patch = Join-Path $PSScriptRoot 'uxplay-bridge.patch'
    & git -C $source apply --reverse --check $patch 2>$null
    if ($LASTEXITCODE -ne 0) {
        & git -C $source apply --check $patch
        if ($LASTEXITCODE -ne 0) { throw 'UxPlay changes conflict with the bridge patch; preserve and review local edits.' }
        & git -C $source apply $patch
        if ($LASTEXITCODE -ne 0) { throw 'Bridge patch failed.' }
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'phone_pipe.c') -Destination (Join-Path $source 'renderers/phone_pipe.c')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'phone_pipe.h') -Destination (Join-Path $source 'renderers/phone_pipe.h')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'phone_diagnostics.h') -Destination (Join-Path $source 'renderers/phone_diagnostics.h')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'phone_diagnostics.h') -Destination (Join-Path $source 'lib/phone_diagnostics.h')
    $env:PATH = (Join-Path $msys 'ucrt64/bin') + ';' + $oldPath
    $cmake = Join-Path $msys 'ucrt64/bin/cmake.exe'
    $build = Join-Path $toolsRoot 'build'
    $profilePrefix = $env:USERPROFILE.Replace('\', '/')
    $prefixMap = '-ffile-prefix-map="' + $profilePrefix + '"=/_/user'
    & $cmake -S $source -B $build -G Ninja '-DCMAKE_BUILD_TYPE=Release' '-DNO_MARCH_NATIVE=ON' "-DCMAKE_C_FLAGS=$prefixMap" "-DCMAKE_CXX_FLAGS=$prefixMap"
    if ($LASTEXITCODE -ne 0) { throw 'CMake configuration failed.' }
    & $cmake --build $build -j 4
    if ($LASTEXITCODE -ne 0) { throw 'Native build failed.' }
    $runtime = Join-Path $toolsRoot 'runtime'
    & $Python (Join-Path $PSScriptRoot 'stage_runtime.py') --msys $msys --executable (Join-Path $build 'uxplay.exe') --output $runtime
    if ($LASTEXITCODE -ne 0) { throw 'Runtime dependency staging failed.' }
    New-Item -ItemType Directory -Force -Path (Join-Path $runtime 'licenses/UxPlay') | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination (Join-Path $runtime 'licenses/UxPlay/LICENSE')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination (Join-Path $runtime 'README.md')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'upstream.json') -Destination (Join-Path $runtime 'upstream.json')
    Write-Output 'AirPlay runtime built locally. No listener or firewall rule was started.'
} finally {
    $env:PATH = $oldPath; $env:MSYSTEM = $oldMsystem; $env:CHERE_INVOKING = $oldChere
}
