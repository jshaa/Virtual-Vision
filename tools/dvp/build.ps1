# Builds VirtualVision's stand-in for the DVP2 SDK's DVPCamera64.dll (64-bit only, like the SDK's DLL) into artifacts/dvp.
#
# MSVC is needed only to build it, not to run it: the DLL links the C runtime statically. The .NET solution does not need
# this script. `vv dvp install` reports when the DLL is missing.
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')] [string] $Configuration = 'Release',
    # Builds the deterministic vendor test double used by the real-camera proxy tests. Never packaged.
    [switch]$BuildTestVendor
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$source = Join-Path $root 'src\native\VirtualVision.Dvp'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw 'vswhere.exe was not found. Install Visual Studio with the C++ workload.' }

$vcvars = $null
foreach ($installation in & $vswhere -all -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath) {
    $candidate = Join-Path $installation 'VC\Auxiliary\Build\vcvarsall.bat'
    if (Test-Path $candidate) { $vcvars = $candidate; break }
}
if ($null -eq $vcvars) { throw 'No Visual Studio with the C++ tools was found.' }

$optimize = if ($Configuration -eq 'Release') { '/O2 /MT /DNDEBUG' } else { '/Od /MTd /D_DEBUG /Zi' }
$out = Join-Path $root 'artifacts\dvp\x64'
$obj = Join-Path $root 'artifacts\obj\dvp\x64'
New-Item -ItemType Directory -Force $out, $obj | Out-Null

$script = Join-Path $obj 'build.cmd'
$testCommands = ''
if ($BuildTestVendor) {
    $testOut = Join-Path $root 'artifacts\dvp-tests\x64'
    New-Item -ItemType Directory -Force $testOut | Out-Null
    $testSource = Join-Path $root 'tests\native\DvpVendorStub.cpp'
    $testCommands = @"
cl /nologo /c /utf-8 /W4 /WX /EHsc /std:c++17 $optimize /DWIN32_LEAN_AND_MEAN /DNOMINMAX /Fo"$obj\DvpVendorStub.obj" "$testSource" || exit /b 1
link /nologo /DLL /OUT:"$testOut\DvpVendorStub.dll" "$obj\DvpVendorStub.obj" || exit /b 1
"@
}
$commandText = @"
@echo off
chcp 65001 >nul
call "$vcvars" x64 >nul || exit /b 1
cd /d "$source" || exit /b 1
cl /nologo /c /utf-8 /W4 /WX /EHsc /std:c++17 $optimize /DWIN32_LEAN_AND_MEAN /DNOMINMAX /Fo"$obj\\" Dvp.cpp || exit /b 1
link /nologo /DLL /DEF:Dvp.def /OUT:"$out\DVPCamera64.dll" "$obj\Dvp.obj" ws2_32.lib ole32.lib windowscodecs.lib || exit /b 1
$testCommands
"@
[System.IO.File]::WriteAllText($script, ($commandText -replace "`r?`n", "`r`n"), (New-Object System.Text.UTF8Encoding($false)))

Write-Host 'Building x64...'
& cmd.exe /c $script
if ($LASTEXITCODE -ne 0) { throw "Build failed (exit code $LASTEXITCODE)." }
Write-Host "  $out\DVPCamera64.dll"
