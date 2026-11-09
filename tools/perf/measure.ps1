param(
    # How long the real-time run lasts. 480 is the 8-hour measurement; shorter runs give a first look.
    [int]$Minutes = 480,
    # Load applied once the run has settled: Modbus TCP connections and gRPC clients, for this many seconds. 0 skips it.
    [int]$LoadSeconds = 60,
    [int]$Connections = 50,
    [int]$GrpcClients = 10,
    # Seconds between resource samples of the vv process.
    [int]$SampleSeconds = 30,
    [string]$OutDir = ''
)
# Measures `vv serve` the way a tester uses it: the sample line running its scenario in real time for a long time, with
# external programs connected. Records the process's memory, handles, threads and CPU over time (samples.csv), the
# load test results (load.json) and the run report with timing jitter (run.json, run.html), then writes summary.md.
# Pass criteria are not decided yet (Q7), so this records numbers and judges nothing.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if ($OutDir -eq '') { $OutDir = Join-Path $root ('artifacts\perf\' + (Get-Date -Format 'yyyyMMdd-HHmm')) }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$vv = Join-Path $root 'src\VirtualVision.Cli\bin\Release\net10.0\vv.exe'
$load = Join-Path $root 'tools\perf\VirtualVision.LoadTest\bin\Release\net10.0\vvload.exe'
& dotnet build (Join-Path $root 'src\VirtualVision.Cli') -c Release -nologo -v q | Out-Null
& dotnet build (Join-Path $root 'tools\perf\VirtualVision.LoadTest') -c Release -nologo -v q | Out-Null
if (-not (Test-Path $vv) -or -not (Test-Path $load)) { throw 'Build failed.' }

# The sample cycle takes about 5.2 s of simulated time; in real time at speed 1 that is also wall time.
$cycles = [math]::Ceiling($Minutes * 60 / 5.2)
$data = Join-Path $OutDir 'data'
New-Item -ItemType Directory -Force -Path $data | Out-Null
$env:VIRTUALVISION_DATA = $data
$project = Join-Path $root 'samples\line-a\line-a.vvproj'
$scenario = Join-Path $root 'samples\line-a\pick-and-place.scenario.json'
$report = Join-Path $OutDir 'run'
$process = Start-Process -FilePath $vv -ArgumentList @('serve', "`"$project`"", '--scenario', "`"$scenario`"", '--cycles', $cycles, '--report', "`"$report`"") `
    -PassThru -NoNewWindow -RedirectStandardOutput (Join-Path $OutDir 'serve.out.txt') -RedirectStandardError (Join-Path $OutDir 'serve.err.txt')
$null = $process.Handle  # Windows PowerShell reports the exit code only if the handle was opened while running.
Write-Host "vv serve started (pid $($process.Id)): $cycles cycles, about $Minutes minutes"

$samples = New-Object System.Collections.Generic.List[object]
$started = Get-Date
$loadDone = $LoadSeconds -le 0
try {
    while (-not $process.HasExited) {
        $process.Refresh()
        $samples.Add([pscustomobject]@{
            Minutes      = [math]::Round(((Get-Date) - $started).TotalMinutes, 2)
            CpuSeconds   = [math]::Round($process.TotalProcessorTime.TotalSeconds, 1)
            WorkingSetMB = [math]::Round($process.WorkingSet64 / 1MB, 1)
            PrivateMB    = [math]::Round($process.PrivateMemorySize64 / 1MB, 1)
            Handles      = $process.HandleCount
            Threads      = $process.Threads.Count
            Phase        = if ($loadDone) { 'run' } else { 'before-load' }
        })
        if (-not $loadDone -and ((Get-Date) - $started).TotalSeconds -ge 60) {
            Write-Host "Load: $Connections Modbus connections, $GrpcClients gRPC clients, $LoadSeconds s"
            & $load --modbus 127.0.0.1:1502 --connections $Connections --grpc http://127.0.0.1:50051 --grpc-clients $GrpcClients `
                --seconds $LoadSeconds --json (Join-Path $OutDir 'load.json') | Tee-Object -FilePath (Join-Path $OutDir 'load.txt')
            $loadDone = $true
            continue
        }
        Start-Sleep -Seconds $SampleSeconds
    }
}
finally {
    if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force }
    Remove-Item Env:VIRTUALVISION_DATA -ErrorAction SilentlyContinue
    $samples | Export-Csv -NoTypeInformation -Path (Join-Path $OutDir 'samples.csv') -Encoding UTF8
}

$first = $samples | Where-Object { $_.Minutes -ge 1 } | Select-Object -First 1
$last = $samples | Select-Object -Last 1
$run = if (Test-Path "$report.json") { Get-Content "$report.json" -Raw -Encoding UTF8 | ConvertFrom-Json } else { $null }
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("# Real-time run: $Minutes minutes")
$lines.Add('')
$lines.Add("Measured $(Get-Date -Format 'yyyy-MM-dd HH:mm') on $env:COMPUTERNAME, $([Environment]::ProcessorCount) logical processors. Exit code $($process.ExitCode).")
$lines.Add('')
$lines.Add('| Item | Value |')
$lines.Add('|---|---|')
if ($run) {
    $lines.Add("| Cycles | $($run.statistics.totalCycles) (passed $($run.statistics.okCycles), failure rate $($run.statistics.failureRate)) |")
    $lines.Add("| Cycle time mean / P95 / max (ms) | $([math]::Round($run.statistics.cycleTime.mean, 1)) / $([math]::Round($run.statistics.cycleTime.p95, 1)) / $([math]::Round($run.statistics.cycleTime.max, 1)) |")
    $lines.Add("| Timing jitter mean / max (ms) | $([math]::Round($run.pacing.meanLatenessMs, 2)) / $([math]::Round($run.pacing.maxLatenessMs, 2)) |")
    $lines.Add("| Stopped early | $($run.stoppedEarly) |")
}
if ($first -and $last) {
    $lines.Add("| Working set, from minute 1 to end (MB) | $($first.WorkingSetMB) -> $($last.WorkingSetMB) (max $(($samples | Measure-Object WorkingSetMB -Maximum).Maximum)) |")
    $lines.Add("| Private memory (MB) | $($first.PrivateMB) -> $($last.PrivateMB) (max $(($samples | Measure-Object PrivateMB -Maximum).Maximum)) |")
    $lines.Add("| Handles | $($first.Handles) -> $($last.Handles) (max $(($samples | Measure-Object Handles -Maximum).Maximum)) |")
    $lines.Add("| Threads | $($first.Threads) -> $($last.Threads) (max $(($samples | Measure-Object Threads -Maximum).Maximum)) |")
    $minutes = [math]::Max(0.01, $last.Minutes - $first.Minutes)
    $settled = $samples | Where-Object { $_.Phase -eq 'run' } | Select-Object -Skip 1 -First 1
    if ($settled -and $settled -ne $last) {
        $lines.Add("| After the load, to the end (leak check) | working set $($settled.WorkingSetMB) -> $($last.WorkingSetMB) MB, private $($settled.PrivateMB) -> $($last.PrivateMB) MB, handles $($settled.Handles) -> $($last.Handles), over $([math]::Round($last.Minutes - $settled.Minutes, 1)) min |")
    }
    $lines.Add("| Average CPU (one core = 100 %) | $([math]::Round(($last.CpuSeconds - $first.CpuSeconds) / ($minutes * 60) * 100, 1)) % |")
}
if (Test-Path (Join-Path $OutDir 'load.txt')) {
    $lines.Add('')
    $lines.Add("## Load at minute 1 ($Connections Modbus TCP connections, $GrpcClients gRPC clients, $LoadSeconds s, as fast as answered)")
    $lines.Add('')
    $lines.Add('```text')
    Get-Content (Join-Path $OutDir 'load.txt') | ForEach-Object { $lines.Add($_) }
    $lines.Add('```')
}
[System.IO.File]::WriteAllLines((Join-Path $OutDir 'summary.md'), $lines, (New-Object System.Text.UTF8Encoding($false)))
Get-Content (Join-Path $OutDir 'summary.md')
