[CmdletBinding()]
param(
    # Build number, shown as 0.1.0-test.<n>. Defaults to the number of commits, which only grows.
    [int]$BuildNumber = -1,
    # test: handed to outside testers, with an end date. release: for sale, no end date.
    [ValidateSet('test', 'release')][string]$Channel = 'test',
    # Days the test build may be used, counted from today. Ignored when -TestExpires is given.
    [int]$TestDays = 90,
    # The last day the test build may run simulations, yyyy-MM-dd.
    [string]$TestExpires = '',
    # Where testers send problem reports: an e-mail address or web page, shown in the app.
    [string]$SupportContact = '',
    # https address of the update feed: a JSON file { "latest": "0.1.0-test.42", "download": "https://...", "notes": "..." }
    # that Help > Check for updates reads. Without it, the app tells testers to ask their contact.
    [string]$UpdateUrl = '',
    # Where a license is bought (web page or e-mail). Release builds show it when a free edition limit is reached.
    [string]$PurchaseUrl = '',
    # python.exe of an environment with tools/cad/requirements.txt installed (for example the folder `vv cad setup`
    # creates). Its Python and packages are bundled so STEP and IGES open without any setup on the tester's PC.
    [string]$CadPython = '',
    # Build without the CAD converter. Testers then need Python and `vv cad setup` for STEP and IGES.
    [switch]$SkipCad,
    # Build without the MX Component replacement, for example until the Mitsubishi terms review is done.
    [switch]$SkipMx,
    # Build without the CONTEC API-DIO stand-in (cdio.dll).
    [switch]$SkipCdio,
    # Build without the Intel RealSense stand-in (Intel.RealSense.dll that streams image files).
    [switch]$SkipRealSense,
    # Build without the DALSA Sapera stand-in (DALSA.SaperaLT.SapClassBasic.dll that streams image files).
    [switch]$SkipSapera,
    # Build without the DVP2 SDK adapter (virtual camera or real-camera image substitution).
    [switch]$SkipDvp,
    # Package even though the terms (legal/test-terms or, for release, legal/terms) are drafts. Never hand such a package to anyone.
    [switch]$AllowDraftTerms,
    # Also build an MSI installer (installer/VirtualVision.Installer.wixproj): Program Files, Start menu, .vvproj files,
    # %ProgramData%\VirtualVision writable by administrators only, and MX registrations removed on uninstall.
    [switch]$Installer,
    # Where the package and zip go. Defaults to artifacts\publish.
    [string]$Output = ''
)
# Builds the package handed to testers: a self-contained folder (no .NET install needed) with the application, `vv`,
# plugins, the CAD converter runtime, the MX Component replacement, samples, SDK, documents in Korean and English,
# terms and open source notices, then checks it runs and zips it. See docs/release-checklist.md for what to check by hand.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $root
# Windows PowerShell leaves $PSScriptRoot empty in parameter defaults, so defaults that need it are set here.
if ($Output -eq '') { $Output = Join-Path $root 'artifacts\publish' }
New-Item -ItemType Directory -Force -Path $Output | Out-Null
$Output = (Resolve-Path $Output).Path

function Step([string]$text) { Write-Host "== $text" -ForegroundColor Cyan }
# Runs a program and fails on a non-zero exit code. Output on stderr alone is not a failure: Windows PowerShell would
# otherwise turn any warning a tool prints into a terminating error.
function Run([string]$file, [string[]]$arguments) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $file @arguments 2>&1 | ForEach-Object { "$_" } }
    finally { $ErrorActionPreference = $previous }
    if ($LASTEXITCODE -ne 0) { throw "$file failed with exit code $LASTEXITCODE" }
}
# True when a Python interpreter can import a module.
function Test-PythonModule([string]$python, [string]$module) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $python -I -c "import $module" 2>&1 | Out-Null; return $LASTEXITCODE -eq 0 }
    catch { return $false }
    finally { $ErrorActionPreference = $previous }
}
# Removes a folder even when it holds paths longer than 260 characters, which Remove-Item cannot delete.
function Remove-Tree([string]$path) {
    if (-not $path -or -not (Test-Path $path)) { return }
    $full = (Resolve-Path $path).Path
    $outputRoot = [System.IO.Path]::GetFullPath($Output).TrimEnd('\') + '\'
    if (-not $full.StartsWith($outputRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove a folder outside the package output: $full"
    }
    Remove-Item -LiteralPath $full -Recurse -Force
    if (Test-Path $full) { throw "Could not remove $full" }
}

# --- Checks before building ------------------------------------------------------------------------------------------
Step 'Checking inputs'
if (Test-Path -LiteralPath (Join-Path $root '.git')) {
    if ((git status --porcelain) -ne $null) { Write-Warning 'The working tree has uncommitted changes. The package will not match its commit.' }
    if ($BuildNumber -lt 0) { $BuildNumber = [int](git rev-list --count HEAD) }
}
elseif ($BuildNumber -lt 0) { throw 'Pass -BuildNumber when building from a source archive without .git.' }
# Each channel ships its own terms: test builds legal/test-terms, release builds legal/terms (the sales terms).
$termsName = if ($Channel -eq 'test') { 'test-terms' } else { 'terms' }
foreach ($terms in "legal\$termsName.ko.txt", "legal\$termsName.en.txt") {
    if (-not (Test-Path $terms)) { throw "$terms is missing. A $Channel build needs its own terms of use." }
    $first = Get-Content $terms -TotalCount 1 -Encoding UTF8
    if ($first -match '초안|DRAFT') {
        if ($AllowDraftTerms) { Write-Warning "$terms is still a draft. Do not hand this package to anyone." }
        else { throw "$terms is still a draft. Replace it with reviewed terms, or pass -AllowDraftTerms for an internal build." }
    }
}
if (-not $SkipCad -and $CadPython -eq '') { throw 'Pass -CadPython <python.exe with tools/cad/requirements.txt installed>, or -SkipCad.' }
$mxSource = Join-Path $root 'artifacts\mxshim'
if (-not $SkipMx) {
    foreach ($arch in 'x86', 'x64') {
        if (-not (Test-Path (Join-Path $mxSource "$arch\VirtualVision.MxShim.dll"))) {
            Step 'Building the MX Component replacement (needs Visual Studio with C++ and ATL)'
            Run 'powershell' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $root 'tools\mxshim\build.ps1'))
            break
        }
    }
}

$cdioSource = Join-Path $root 'artifacts\cdio'
if (-not $SkipCdio) {
    foreach ($arch in 'x86', 'x64') {
        if (-not (Test-Path (Join-Path $cdioSource "$arch\cdio.dll"))) {
            Step 'Building the CONTEC API-DIO stand-in (needs Visual Studio with C++)'
            Run 'powershell' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $root 'tools\cdio\build.ps1'))
            break
        }
    }
}

if (-not $SkipDvp) {
    Step 'Building the DVP2 camera adapter (needs Visual Studio with C++)'
    Run 'powershell' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $root 'tools\dvp\build.ps1'))
}

# No debug symbols, API documentation files or resource folders for languages the product does not offer.
$stamp = @('-p:DebugType=none', '-p:GenerateDocumentationFile=false', '-p:SatelliteResourceLanguages=en%3Bko', "-p:VvChannel=$Channel", "-p:VvBuildNumber=$BuildNumber", "-p:VvTestDays=$TestDays")
if ($TestExpires -ne '') { $stamp += "-p:VvTestExpires=$TestExpires" }
if ($SupportContact -ne '') { $stamp += "-p:VvSupportContact=$SupportContact" }
if ($UpdateUrl -ne '') { $stamp += "-p:VvUpdateUrl=$UpdateUrl" }
if ($PurchaseUrl -ne '') { $stamp += "-p:VvPurchaseUrl=$PurchaseUrl" }

# --- Build -----------------------------------------------------------------------------------------------------------
$staging = Join-Path $Output 'staging'
Remove-Tree $staging
New-Item -ItemType Directory -Force -Path $staging | Out-Null

Step "Publishing the application and vv ($Channel, build $BuildNumber)"
foreach ($project in 'src\VirtualVision.App.Wpf\VirtualVision.App.Wpf.csproj', 'src\VirtualVision.Cli\VirtualVision.Cli.csproj') {
    Run 'dotnet' (@('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-o', $staging, '-nologo', '-v', 'q') + $stamp)
}
$version = (Run (Join-Path $staging 'vv.exe') @('version') | Select-Object -First 1) -replace '^VirtualVision ', '' -replace ' \(.*$', ''
$package = Join-Path $Output "VirtualVision-$version"
Remove-Tree $package
if (-not ([System.IO.Path]::GetFullPath($staging)).StartsWith($Output.TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase) -or
    -not ([System.IO.Path]::GetFullPath($package)).StartsWith($Output.TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
    throw 'Package paths must stay inside the output folder.'
}
Move-Item -LiteralPath $staging -Destination $package

Step 'Copying plugins, samples and SDK'
Copy-Item -Recurse (Join-Path $root 'artifacts\plugins') (Join-Path $package 'plugins') -Force
Copy-Item -Recurse (Join-Path $root 'samples') (Join-Path $package 'samples') -Force
New-Item -ItemType Directory -Force (Join-Path $package 'sdk') | Out-Null
Get-ChildItem (Join-Path $root 'sdk') -Recurse -File |
    Where-Object { $_.FullName -notmatch '\\(bin|obj|__pycache__|\.vs)\\' } |
    ForEach-Object {
        $relative = $_.FullName.Substring((Join-Path $root 'sdk').Length + 1)
        $target = Join-Path (Join-Path $package 'sdk') $relative
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Copy-Item $_.FullName $target
    }

if (-not $SkipMx) {
    Step 'Copying the MX Component replacement'
    foreach ($arch in 'x86', 'x64') {
        New-Item -ItemType Directory -Force (Join-Path $package "mxshim\$arch") | Out-Null
        Copy-Item (Join-Path $mxSource "$arch\VirtualVision.MxShim.dll") (Join-Path $package "mxshim\$arch") -Force
    }
}

if (-not $SkipCdio) {
    Step 'Copying the CONTEC API-DIO stand-in'
    foreach ($arch in 'x86', 'x64') {
        New-Item -ItemType Directory -Force (Join-Path $package "cdio\$arch") | Out-Null
        Copy-Item (Join-Path $cdioSource "$arch\cdio.dll") (Join-Path $package "cdio\$arch") -Force
    }
}

if (-not $SkipRealSense) {
    Step 'Building and copying the Intel RealSense stand-in (frames from image files)'
    Run 'dotnet' @('build', (Join-Path $root 'src\VirtualVision.RealSense\VirtualVision.RealSense.csproj'), '-c', 'Release', '-nologo', '-v', 'q', '-p:DebugType=none', '-p:GenerateDocumentationFile=false')
    New-Item -ItemType Directory -Force (Join-Path $package 'realsense') | Out-Null
    Copy-Item (Join-Path $root 'src\VirtualVision.RealSense\bin\Release\net48\Intel.RealSense.dll') (Join-Path $package 'realsense') -Force
}

if (-not $SkipSapera) {
    Step 'Building and copying the DALSA Sapera stand-in (frames from image files)'
    Run 'dotnet' @('build', (Join-Path $root 'src\VirtualVision.Sapera\VirtualVision.Sapera.csproj'), '-c', 'Release', '-nologo', '-v', 'q', '-p:DebugType=none', '-p:GenerateDocumentationFile=false')
    New-Item -ItemType Directory -Force (Join-Path $package 'sapera') | Out-Null
    Copy-Item (Join-Path $root 'src\VirtualVision.Sapera\bin\Release\net48\DALSA.SaperaLT.SapClassBasic.dll') (Join-Path $package 'sapera') -Force
}

if (-not $SkipDvp) {
    Step 'Copying the DVP2 camera adapter'
    $dvpDestination = Join-Path $package 'dvp\x64'
    New-Item -ItemType Directory -Force $dvpDestination | Out-Null
    Copy-Item -LiteralPath (Join-Path $root 'artifacts\dvp\x64\DVPCamera64.dll') -Destination $dvpDestination -Force
    if (-not (Test-Path -LiteralPath (Join-Path $dvpDestination 'DVPCamera64.dll'))) { throw 'The DVP2 adapter is missing from the package.' }
}

# --- CAD converter runtime -------------------------------------------------------------------------------------------
$runtime = Join-Path $package 'tools\cad\runtime'
Copy-Item (Join-Path $root 'tools\cad\requirements.txt') (Join-Path $package 'tools\cad') -Force
if (-not $SkipCad) {
    Step 'Bundling the CAD converter runtime'
    $basePrefix = (& $CadPython -I -c 'import sys; print(sys.base_prefix)').Trim()
    $sitePackages = (& $CadPython -I -c "import sysconfig; print(sysconfig.get_paths()['purelib'])").Trim()
    if (-not (Test-Path (Join-Path $basePrefix 'python.exe'))) { throw "No Python installation at $basePrefix." }
    # A Windows Python folder is relocatable: python.exe finds its standard library next to itself.
    # The installation's own packages, tests, IDLE, Tk and headers are not needed to convert CAD files. Excluded while
    # copying, since the installation's site-packages alone can be gigabytes.
    $skip = @('Lib\site-packages', 'Lib\test', 'Lib\idlelib', 'Lib\tkinter', 'Lib\turtledemo', 'tcl', 'Doc', 'Tools', 'Scripts', 'include', 'libs') |
        ForEach-Object { Join-Path $basePrefix $_ }
    # robocopy reports success with exit codes below 8.
    & robocopy $basePrefix $runtime /E /NFL /NDL /NJH /NJS /NP /XD __pycache__ @skip | Out-Null
    if ($LASTEXITCODE -ge 8) { throw 'Copying Python failed.' }
    & robocopy $sitePackages (Join-Path $runtime 'Lib\site-packages') /E /NFL /NDL /NJH /NJS /NP /XD __pycache__ pip setuptools _distutils_hack | Out-Null
    if ($LASTEXITCODE -ge 8) { throw 'Copying the CAD packages failed.' }
    $global:LASTEXITCODE = 0
    Get-ChildItem (Join-Path $runtime 'Lib\site-packages') -Directory -Filter 'pip-*.dist-info' | Remove-Item -Recurse -Force

    Step 'Checking the bundled converter on a STEP file'
    $probe = Join-Path $Output 'cad-probe.stl'
    $env:PYTHONHOME = $null; $env:PYTHONPATH = $null
    Run (Join-Path $runtime 'python.exe') @((Join-Path $package 'tools\cad\cad_to_stl.py'), (Join-Path $root 'tests\VirtualVision.Application.Tests\Fixtures\box-mm.step'), $probe)
    if (-not (Test-Path $probe) -or (Get-Item $probe).Length -eq 0) { throw 'The bundled converter produced no mesh.' }
    Remove-Item $probe
}

# --- Documents, terms, notices ---------------------------------------------------------------------------------------
Step 'Documents'
$mdPython = @($CadPython, 'python') | Where-Object { $_ -ne '' -and (Test-PythonModule $_ 'markdown') } | Select-Object -First 1
$hasMarkdown = $null -ne $mdPython
$global:LASTEXITCODE = 0
if (-not $hasMarkdown) { Write-Warning "Python's markdown package was not found; documents are shipped as .md files." }
$documents = @{
    ko = @{ '03-user-guide' = 'docs\03-user-guide.md'; 'release-notes' = 'docs\release-notes.md'; '09-tutorial-mx' = 'docs\09-tutorial-mx.md' }
    en = @{ '03-user-guide' = 'docs\en\03-user-guide.md'; 'release-notes' = 'docs\en\release-notes.md'; 'README' = 'docs\en\README.md'; '09-tutorial-mx' = 'docs\en\09-tutorial-mx.md' }
}
foreach ($language in $documents.Keys) {
    $folder = Join-Path $package "docs\$language"
    New-Item -ItemType Directory -Force $folder | Out-Null
    foreach ($name in $documents[$language].Keys) {
        $source = Join-Path $root $documents[$language][$name]
        if (-not (Test-Path $source)) { Write-Warning "$source is missing."; continue }
        if ($hasMarkdown) { Run $mdPython @('-I', (Join-Path $root 'build\md2html.py'), $source, (Join-Path $folder "$name.html"), "VirtualVision $name") }
        else { Copy-Item $source (Join-Path $folder "$name.md") }
    }
}
New-Item -ItemType Directory -Force (Join-Path $package 'legal') | Out-Null
Copy-Item (Join-Path $root "legal\$termsName.*.txt") (Join-Path $package 'legal') -Force

Step 'Open source notices'
$notices = @{ Output = (Join-Path $package 'THIRD-PARTY-NOTICES.txt'); LicenseDir = (Join-Path $package 'licenses') }
if (-not $SkipCad) { $notices.PythonRuntime = $runtime }
& (Join-Path $root 'build\third-party-notices.ps1') @notices

$product = (Run (Join-Path $package 'vv.exe') @('version')) -join "`r`n"
[System.IO.File]::WriteAllText((Join-Path $package 'BUILD-INFO.txt'), $product + "`r`n" + "Contact: $SupportContact`r`n", (New-Object System.Text.UTF8Encoding($false)))

# --- Check the package runs on its own -------------------------------------------------------------------------------
Step 'Checking the package'
$data = Join-Path $Output 'check-data'
Remove-Tree $data
$env:VIRTUALVISION_DATA = $data
try {
    $plugins = Run (Join-Path $package 'vv.exe') @('plugins')
    if (@($plugins).Count -lt 7) { throw "Expected 7 plugins, got:`n$($plugins -join "`n")" }
    $sample = @('run', (Join-Path $package 'samples\line-a\line-a.vvproj'), (Join-Path $package 'samples\line-a\pick-and-place.scenario.json'), '--cycles', '3')
    if ($Channel -eq 'release') {
        # Without a license a release build is the free edition, which runs scenarios on screen only: vv run must refuse.
        $previous = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try { & (Join-Path $package 'vv.exe') @sample 2>&1 | Out-Null } finally { $ErrorActionPreference = $previous }
        if ($LASTEXITCODE -ne 2) { throw "The free edition should refuse vv run with exit code 2, got $LASTEXITCODE" }
        Run (Join-Path $package 'vv.exe') @('license', 'status') | Out-Null
    }
    else {
        Run (Join-Path $package 'vv.exe') $sample
    }
    if (-not $SkipCad) {
        Run (Join-Path $package 'vv.exe') @('cad', 'inspect', (Join-Path $root 'tests\VirtualVision.Application.Tests\Fixtures\box-mm.step'))
    }
}
finally {
    Remove-Item Env:VIRTUALVISION_DATA -ErrorAction SilentlyContinue
}

Step 'Zipping'
$zip = "$package.zip"
if (Test-Path $zip) { Remove-Item $zip }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($package, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
$size = [math]::Round((Get-Item $zip).Length / 1MB)

if ($Installer) {
    Step 'Building the installer'
    # Windows Installer compares only three version parts, so the build number takes the third: 0.1.0-test.38 -> 0.1.38.
    $numbers = ($version -split '-')[0].Split('.')
    $msiVersion = "$($numbers[0]).$($numbers[1]).$BuildNumber"
    $msiOut = Join-Path $Output 'msi'
    Run 'dotnet' @('build', (Join-Path $root 'installer\VirtualVision.Installer.wixproj'), '-c', 'Release', '-nologo', '-v', 'q',
        "-p:PackageDir=$package", "-p:ProductVersion=$msiVersion", '-o', $msiOut)
    $msi = "$package.msi"
    Move-Item (Join-Path $msiOut 'VirtualVision.msi') $msi -Force
    Remove-Tree $msiOut
}

Write-Host ''
Write-Host "Package: $zip ($size MB)" -ForegroundColor Green
if ($Installer) { Write-Host "Installer: $msi ($([math]::Round((Get-Item $msi).Length / 1MB)) MB, version $msiVersion)" -ForegroundColor Green }
Write-Host $product
