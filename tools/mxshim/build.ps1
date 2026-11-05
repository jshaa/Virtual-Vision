# Builds the MX Component replacement for x86 and x64 into artifacts/mxshim.
#
# MSVC with ATL is needed only to build the shim, not to run it: the DLLs link the C and ATL runtimes statically. The .NET
# solution does not need this script. `vv mx` reports when the DLLs are missing.
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')] [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$source = Join-Path $root 'src\native\VirtualVision.MxShim'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw 'vswhere.exe was not found. Install Visual Studio with the C++ workload and ATL.' }

$vcvars = $null
foreach ($installation in & $vswhere -all -products * -requires Microsoft.VisualStudio.Component.VC.ATL -property installationPath) {
    $candidate = Join-Path $installation 'VC\Auxiliary\Build\vcvarsall.bat'
    if (Test-Path $candidate) { $vcvars = $candidate; break }
}
if ($null -eq $vcvars) { throw 'No Visual Studio with C++ ATL was found.' }

$optimize = if ($Configuration -eq 'Release') { '/O2 /MT /DNDEBUG' } else { '/Od /MTd /D_DEBUG /Zi' }

foreach ($arch in 'x86', 'x64') {
    $out = Join-Path $root "artifacts\mxshim\$arch"
    $obj = Join-Path $root "artifacts\obj\mxshim\$arch"
    New-Item -ItemType Directory -Force $out, $obj | Out-Null
    $midlEnv = if ($arch -eq 'x86') { 'win32' } else { 'x64' }

    $script = Join-Path $obj 'build.cmd'
    @"
@echo off
call "$vcvars" $arch >nul || exit /b 1
cd /d "$source" || exit /b 1
midl /nologo /$midlEnv /W1 /out "$obj" /h MxShim_h.h /iid MxShim_i.c /tlb MxShim.tlb /dlldata nul /proxy nul MxShim.idl || exit /b 1
echo 1 TYPELIB "$($obj.Replace('\', '\\'))\\MxShim.tlb" > "$obj\MxShim.rc"
rc /nologo /fo "$obj\MxShim.res" "$obj\MxShim.rc" || exit /b 1
cl /nologo /c /utf-8 /W4 /WX /wd4100 /wd4505 /EHsc /std:c++17 $optimize /DUNICODE /D_UNICODE /D_WINDLL /D_USRDLL /DWIN32_LEAN_AND_MEAN /I "$obj" /I "$source" /Fo"$obj\\" MxCore.cpp MxShim.cpp || exit /b 1
cl /nologo /c /W3 /MT /I "$obj" /Fo"$obj\\" /Tc "$obj\MxShim_i.c" || exit /b 1
link /nologo /DLL /DEF:MxShim.def /OUT:"$out\VirtualVision.MxShim.dll" "$obj\MxCore.obj" "$obj\MxShim.obj" "$obj\MxShim_i.obj" "$obj\MxShim.res" ws2_32.lib ole32.lib oleaut32.lib uuid.lib user32.lib gdi32.lib advapi32.lib || exit /b 1
"@ | Set-Content -Path $script -Encoding ASCII

    Write-Host "Building $arch..."
    & cmd.exe /c $script
    if ($LASTEXITCODE -ne 0) { throw "Build failed for $arch (exit code $LASTEXITCODE)." }
    Write-Host "  $out\VirtualVision.MxShim.dll"
}
