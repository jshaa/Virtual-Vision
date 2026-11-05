param([Parameter(Mandatory = $true)][string]$Exe)
# Drives the legacy "Connect" button via UI Automation, with and without a port conflict on 30000.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]

function Invoke-ConnectOnCmdTab($proc) {
    $deadline = (Get-Date).AddSeconds(25)
    while ($proc.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline -and -not $proc.HasExited) { Start-Sleep -Milliseconds 300; $proc.Refresh() }
    if ($proc.HasExited) { Write-Output "exited-before-window code=$($proc.ExitCode)"; return }
    $win = $AE::FromHandle($proc.MainWindowHandle)
    $tabs = $win.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::TabItem)))
    Write-Output ("tabs=" + $tabs.Count)
    $tabs[2].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 800
    $btn = $win.FindFirst($TS::Descendants, (New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Button)),
        (New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, "Connect")))))
    if ($null -eq $btn) { Write-Output "connect-button-not-found"; return }
    $btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Write-Output "connect-invoked"
}
function Stop-Proc($proc) { if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -Confirm:$false; $proc.WaitForExit(5000) | Out-Null } }

Write-Output "=== A: port 30000 free"
$p = Start-Process -FilePath $Exe -PassThru
try {
    Invoke-ConnectOnCmdTab $p
    Start-Sleep -Seconds 2
    $p.Refresh()
    Write-Output ("alive=" + (-not $p.HasExited))
    Write-Output ("listener=" + ((Get-NetTCPConnection -LocalPort 30000 -State Listen -ErrorAction SilentlyContinue | ForEach-Object { $_.LocalAddress + ":" + $_.LocalPort }) -join ","))
} finally { Stop-Proc $p }

Start-Sleep -Seconds 1
Write-Output "=== B: port 30000 occupied"
$occupier = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Any, 30000)
$occupier.Start()
$p = Start-Process -FilePath $Exe -PassThru
try {
    Invoke-ConnectOnCmdTab $p
    $d = (Get-Date).AddSeconds(15); while (-not $p.HasExited -and (Get-Date) -lt $d) { Start-Sleep -Milliseconds 300 }
    $p.Refresh()
    if ($p.HasExited) { Write-Output ("exited=True exitCode=" + $p.ExitCode) } else { Write-Output ("exited=False responding=" + $p.Responding) }
} finally { Stop-Proc $p; $occupier.Stop() }
