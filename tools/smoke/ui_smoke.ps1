param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [Parameter(Mandatory = $true)][string]$Project,
    [Parameter(Mandatory = $true)][string]$Scenario,
    [Parameter(Mandatory = $true)][string]$OutDir
)
# End-to-end check of the real application through UI Automation: opens a project, operates a device by hand, runs a
# scenario, and closes cleanly. Saves a screenshot of the application's own window at each stage.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @"
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public static class WindowShot {
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    public static void Save(IntPtr h, string path) {
        RECT r; GetWindowRect(h, out r);
        using (var b = new Bitmap(r.R - r.L, r.B - r.T))
        using (var g = Graphics.FromImage(b)) {
            var dc = g.GetHdc();
            PrintWindow(h, dc, 2);
            g.ReleaseHdc(dc);
            b.Save(path, ImageFormat.Png);
        }
    }
}
"@ -ReferencedAssemblies System.Drawing

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

function By($prop, $value) { New-Object System.Windows.Automation.PropertyCondition($prop, $value) }
function Find($root, $type, $name) {
    $cond = New-Object System.Windows.Automation.AndCondition((By $AE::ControlTypeProperty $type), (By $AE::NameProperty $name))
    $deadline = (Get-Date).AddSeconds(8)
    while ((Get-Date) -lt $deadline) {
        $el = $root.FindFirst($TS::Descendants, $cond)
        if ($null -ne $el) { return $el }
        Start-Sleep -Milliseconds 150
    }
    throw "Not found: $name"
}
function Click($root, $name) {
    $btn = Find $root $CT::Button $name
    $btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Write-Output "clicked: $name"
}
function Tab($root, $name) {
    $tab = Find $root $CT::TabItem $name
    $tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 400
}
function Toggle($root, $name) {
    $radio = Find $root $CT::RadioButton $name
    $radio.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 400
}
function Shot($handle, $name) { [WindowShot]::Save($handle, (Join-Path $OutDir "$name.png")); Write-Output "shot: $name" }
function TextOf($root, $contains) {
    $all = $root.FindAll($TS::Descendants, (By $AE::ControlTypeProperty $CT::Text))
    foreach ($t in $all) { if ($t.Current.Name -like "*$contains*") { return $t.Current.Name } }
    return $null
}

$p = Start-Process -FilePath $Exe -ArgumentList @("`"$Project`"", "`"$Scenario`"") -PassThru
try {
    $deadline = (Get-Date).AddSeconds(25)
    while ($p.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline -and -not $p.HasExited) { Start-Sleep -Milliseconds 300; $p.Refresh() }
    if ($p.HasExited) { throw "Exited early, code $($p.ExitCode)" }
    $h = $p.MainWindowHandle
    $win = $AE::FromHandle($h)
    Start-Sleep -Seconds 2
    Write-Output ("title: " + $win.Current.Name)
    Shot $h "1-design"

    # Selecting a device through the list works in every mode.
    $item = Find $win $CT::ListItem "cam1"
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 500
    Shot $h "2-selected"

    Tab $win "3D 뷰"
    Start-Sleep -Seconds 1
    Shot $h "3-3d"
    Tab $win "2D 배치"

    Toggle $win "수동"
    Click $win "▶ 시작"
    Start-Sleep -Seconds 2
    Click $win "트리거"
    Start-Sleep -Seconds 1
    Shot $h "4-manual"
    Tab $win "외부 프로그램"
    Start-Sleep -Milliseconds 500
    Shot $h "5-external"
    Tab $win "로그"
    Click $win "■ 정지"
    Start-Sleep -Seconds 1

    Toggle $win "자동"
    Tab $win "시나리오"
    Start-Sleep -Milliseconds 300
    $combo = $win.FindFirst($TS::Descendants, (By $AE::ControlTypeProperty $CT::ComboBox))
    $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Start-Sleep -Milliseconds 300
    $fast = $combo.FindFirst($TS::Descendants, (By $AE::ControlTypeProperty $CT::ListItem))
    $items = $combo.FindAll($TS::Descendants, (By $AE::ControlTypeProperty $CT::ListItem))
    $items[1].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    Start-Sleep -Milliseconds 300
    Click $win "▶ 시나리오 실행"
    Start-Sleep -Seconds 4
    Tab $win "택타임"
    Start-Sleep -Seconds 1
    Shot $h "6-auto"
    Write-Output ("status: " + (TextOf $win "완료"))
    Click $win "■ 정지"
    Start-Sleep -Seconds 1
    Toggle $win "설계"
    Start-Sleep -Milliseconds 500

    $win.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    if ($p.WaitForExit(15000)) { Write-Output ("closed exit-code=" + $p.ExitCode) } else { Write-Output "did-not-close"; Shot $h "x-stuck" }
}
finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force -Confirm:$false }
}
