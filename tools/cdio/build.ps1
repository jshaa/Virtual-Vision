# Builds VirtualVision's stand-in for CONTEC API-DIO cdio.dll, for x86 and x64, into artifacts/cdio.
#
# MSVC is needed only to build it, not to run it: the DLLs link the C runtime statically. The .NET solution does not need
# this script. `vv cdio install` reports when the DLLs are missing.
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')] [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$source = Join-Path $root 'src\native\VirtualVision.Cdio'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw 'vswhere.exe was not found. Install Visual Studio with the C++ workload.' }

$vcvars = $null
foreach ($installation in & $vswhere -all -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath) {
    $candidate = Join-Path $installation 'VC\Auxiliary\Build\vcvarsall.bat'
    if (Test-Path $candidate) { $vcvars = $candidate; break }
}
if ($null -eq $vcvars) { throw 'No Visual Studio with the C++ tools was found.' }

$optimize = if ($Configuration -eq 'Release') { '/O2 /MT /DNDEBUG' } else { '/Od /MTd /D_DEBUG /Zi' }

foreach ($arch in 'x86', 'x64') {
    $out = Join-Path $root "artifacts\cdio\$arch"
    $obj = Join-Path $root "artifacts\obj\cdio\$arch"
    New-Item -ItemType Directory -Force $out, $obj | Out-Null

    $script = Join-Path $obj 'build.cmd'
    @"
@echo off
call "$vcvars" $arch >nul || exit /b 1
cd /d "$source" || exit /b 1
cl /nologo /c /utf-8 /W4 /WX /EHsc /std:c++17 $optimize /DWIN32_LEAN_AND_MEAN /Fo"$obj\\" Cdio.cpp || exit /b 1
link /nologo /DLL /DEF:Cdio.def /OUT:"$out\cdio.dll" "$obj\Cdio.obj" ws2_32.lib || exit /b 1
"@ | Set-Content -Path $script -Encoding ASCII

    Write-Host "Building $arch..."
    & cmd.exe /c $script
    if ($LASTEXITCODE -ne 0) { throw "Build failed for $arch (exit code $LASTEXITCODE)." }
    Write-Host "  $out\cdio.dll"
}
