# End-to-end check of the MX Component replacement with a program built the way customers build theirs.
#
# 1. Builds a 32-bit .NET Framework client against the product's own interop assemblies (needs MX Component installed).
# 2. Starts the sample virtual PLC with `vv serve`.
# 3. Runs the client with a registration-free manifest, so this PC's registry is not touched. A TreatAs install, which is
#    what customers use, sends the same class IDs to the same DLL.
[CmdletBinding()]
param(
    [string] $Vv = ''
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..\..')
$product = 'C:\Program Files (x86)\MELSOFT\ACT\Control'
$shim = Join-Path $root 'artifacts\mxshim\x86\VirtualVision.MxShim.dll'
if (-not (Test-Path "$product\ActUtlType.dll")) { throw 'MX Component is not installed: the client needs its interop to build.' }
if (-not (Test-Path $shim)) { throw 'Build the shim first: tools/mxshim/build.ps1' }
if ($Vv -eq '') { $Vv = Join-Path $root 'src\VirtualVision.Cli\bin\Debug\net10.0\vv.exe' }

$work = Join-Path $root 'artifacts\obj\mxshim-verify'
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $work | Out-Null

$sdk = Get-ChildItem 'C:\Program Files (x86)\Microsoft SDKs\Windows\v10.0A\bin' -Directory -Filter 'NETFX 4.*' | Sort-Object Name -Descending | Select-Object -First 1
$tlbimp = Join-Path $sdk.FullName 'tlbimp.exe'
$aximp = Join-Path $sdk.FullName 'aximp.exe'
$csc = Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\csc.exe'

Push-Location $work
try {
    & $tlbimp "$product\ActUtlType.tlb" /out:ActUtlTypeLib.dll /namespace:ActUtlTypeLib /silent | Out-Null
    & $aximp "$product\ActUtlType.dll" /rcw:ActUtlTypeLib.dll /out:AxActUtlTypeLib.dll /silent | Out-Null
    & $csc /nologo /platform:x86 /target:exe /nowin32manifest /out:MxClient.exe /r:ActUtlTypeLib.dll /r:AxActUtlTypeLib.dll /r:System.Windows.Forms.dll (Join-Path $PSScriptRoot 'MxClient.cs')
    if ($LASTEXITCODE -ne 0) { throw 'The client did not compile.' }

    Copy-Item $shim $work
    @"
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
  <assemblyIdentity type="win32" name="MxClient" version="1.0.0.0" processorArchitecture="x86"/>
  <file name="VirtualVision.MxShim.dll">
    <comClass clsid="{63885648-1785-41A4-82D5-C578D29E4DA8}" threadingModel="Both" progid="ActUtlType.ActUtlType" miscStatus="invisibleatruntime,recomposeonresize,cantlinkinside,insideout,activatewhenvisible,setclientsitefirst"/>
  </file>
</assembly>
"@ | Set-Content -Path (Join-Path $work 'MxClient.exe.manifest') -Encoding UTF8
    "[station]`r`n1=127.0.0.1:5000`r`n" | Set-Content -Path (Join-Path $work 'mxshim.ini') -Encoding ASCII

    $server = Start-Process -FilePath $Vv -ArgumentList @('serve', (Join-Path $root 'samples\mx\mx-demo.vvproj'), '--port', '0') -PassThru -WindowStyle Hidden
    try {
        $deadline = (Get-Date).AddSeconds(20)
        do {
            Start-Sleep -Milliseconds 250
            $ready = Get-NetTCPConnection -State Listen -LocalPort 5000 -ErrorAction SilentlyContinue
        } until ($ready -or (Get-Date) -gt $deadline -or $server.HasExited)
        if (-not $ready) { throw 'The virtual PLC did not start listening on 5000.' }

        & (Join-Path $work 'MxClient.exe')
        $exit = $LASTEXITCODE
    }
    finally {
        if (-not $server.HasExited) { Stop-Process -Id $server.Id -Force }
    }
}
finally {
    Pop-Location
}

exit $exit
