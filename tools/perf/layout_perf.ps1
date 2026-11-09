param(
    [string]$Exe = '',
    [int]$Devices = 100,
    [int]$CadDevices = 10,
    [int]$Triangles = 1000000,
    [string]$OutDir = ''
)
# Measures how the screen copes with a large line: generates a project (tools/perf/make_large_line.py), opens it in the
# real application with view timing logged (VIRTUALVISION_PERF_LOG=1), then through UI Automation selects devices in 2D
# and 3D, starts and stops a run, and summarizes the logged 2D draw and 3D rebuild times plus the wall time of each step.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if ($Exe -eq '') { $Exe = Join-Path $root 'src\VirtualVision.App.Wpf\bin\Debug\net10.0-windows\VirtualVision.exe' }
if ($OutDir -eq '') { $OutDir = Join-Path $root ('artifacts\perf\layout-' + (Get-Date -Format 'yyyyMMdd-HHmm')) }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
& python -I (Join-Path $PSScriptRoot 'make_large_line.py') $OutDir --devices $Devices --cad-devices $CadDevices --triangles $Triangles
if ($LASTEXITCODE -ne 0) { throw 'Could not generate the project.' }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
function By($p, $v) { New-Object System.Windows.Automation.PropertyCondition($p, $v) }
function Find($root, $type, $name) {
    $cond = New-Object System.Windows.Automation.AndCondition((By $AE::ControlTypeProperty $type), (By $AE::NameProperty $name))
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) { $el = $root.FindFirst($TS::Descendants, $cond); if ($el) { return $el }; Start-Sleep -Milliseconds 100 }
    throw "Not found: $name"
}
$steps = New-Object System.Collections.Generic.List[object]
function Timed([string]$name, [scriptblock]$action) {
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    & $action
    # The step is done when the window answers UI Automation again, which needs its dispatcher to be idle.
    $null = $script:win.Current.Name
    $steps.Add([pscustomobject]@{ Step = $name; Ms = [math]::Round($clock.Elapsed.TotalMilliseconds) })
}

$data = Join-Path $OutDir 'data'
New-Item -ItemType Directory -Force -Path $data | Out-Null
[System.IO.File]::WriteAllText((Join-Path $data 'settings.json'), '{ "language": "ko" }')
$env:VIRTUALVISION_DATA = $data
$env:VIRTUALVISION_PERF_LOG = '1'
$project = Join-Path $OutDir 'large-line.vvproj'
$clock = [System.Diagnostics.Stopwatch]::StartNew()
$p = Start-Process -FilePath $Exe -ArgumentList "`"$project`"" -PassThru
try {
    while ($p.MainWindowHandle -eq 0 -and $clock.Elapsed.TotalSeconds -lt 60) { Start-Sleep -Milliseconds 100; $p.Refresh() }
    $script:win = $AE::FromHandle($p.MainWindowHandle)
    $null = Find $win $CT::ListItem 'eq1'
    $steps.Add([pscustomobject]@{ Step = 'open project (start to list shown)'; Ms = [math]::Round($clock.Elapsed.TotalMilliseconds) })

    # The device list is virtualized, so only rows near the top exist for UI Automation. Any selection redraws all devices.
    $list = @(2, 4, 6, 8, 3) | ForEach-Object { "eq$_" }
    foreach ($id in $list) {
        Timed "2D select $id" { (Find $win $CT::ListItem $id).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
    }

    Timed '3D tab (first build, meshes start loading)' { (Find $win $CT::TabItem '3D 뷰').GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
    # Wait for the large meshes: the 3D view rebuilds once they are read.
    $log = Get-ChildItem (Join-Path $data 'logs') -Filter '*.log' | Select-Object -First 1
    $deadline = (Get-Date).AddSeconds(120)
    $meshClock = [System.Diagnostics.Stopwatch]::StartNew()
    if ($CadDevices -gt 0) {
        do { Start-Sleep -Milliseconds 500; $loads = @(Select-String -Path $log.FullName -Pattern 'cad-load').Count } while ($loads -lt 1 -and (Get-Date) -lt $deadline)
    }
    $steps.Add([pscustomobject]@{ Step = 'large meshes read and shown (approx.)'; Ms = [math]::Round($meshClock.Elapsed.TotalMilliseconds) })
    Start-Sleep -Seconds 2

    foreach ($id in $list) {
        Timed "3D select $id" { (Find $win $CT::ListItem $id).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
    }

    Timed 'manual mode' { (Find $win $CT::RadioButton '수동').GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
    Timed 'start run' { (Find $win $CT::Button '▶ 시작').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Seconds 2 }
    Timed 'stop run' { (Find $win $CT::Button '■ 정지').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Seconds 1 }
    $p.Refresh()
    $steps.Add([pscustomobject]@{ Step = 'working set at end (MB)'; Ms = [math]::Round($p.WorkingSet64 / 1MB) })
}
finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
    Remove-Item Env:VIRTUALVISION_DATA, Env:VIRTUALVISION_PERF_LOG -ErrorAction SilentlyContinue
}

$passes = Select-String -Path (Join-Path $data 'logs\*.log') -Pattern 'View pass (\S+): (\d+) devices, ([\d.]+) ms|Slow view pass (\S+): (\d+) devices, ([\d.]+) ms' |
    ForEach-Object {
        $m = $_.Matches[0]
        $kind = if ($m.Groups[1].Success) { $m.Groups[1].Value } else { $m.Groups[4].Value }
        $ms = [double]::Parse($(if ($m.Groups[3].Success) { $m.Groups[3].Value } else { $m.Groups[6].Value }), [System.Globalization.CultureInfo]::InvariantCulture)
        [pscustomobject]@{ Kind = $kind; Ms = $ms }
    }
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("# Layout performance: $Devices devices, $CadDevices with a $Triangles-triangle mesh")
$lines.Add('')
$lines.Add("Measured $(Get-Date -Format 'yyyy-MM-dd HH:mm') on $env:COMPUTERNAME ($Exe).")
$lines.Add('')
$lines.Add('| Pass | Count | Median ms | Max ms |')
$lines.Add('|---|---|---|---|')
foreach ($group in ($passes | Group-Object Kind)) {
    $sorted = $group.Group.Ms | Sort-Object
    $lines.Add("| $($group.Name) | $($sorted.Count) | $([math]::Round($sorted[[int][math]::Floor(($sorted.Count - 1) / 2)], 1)) | $([math]::Round(($sorted | Measure-Object -Maximum).Maximum, 1)) |")
}
$lines.Add('')
$lines.Add('| Step | Wall ms |')
$lines.Add('|---|---|')
foreach ($step in $steps) { $lines.Add("| $($step.Step) | $($step.Ms) |") }
[System.IO.File]::WriteAllLines((Join-Path $OutDir 'summary.md'), $lines, (New-Object System.Text.UTF8Encoding($false)))
Get-Content (Join-Path $OutDir 'summary.md')
