param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$CadRoot = "D:\[virtual]"
)
# Imports real CAD files through the real application: file dialog, import dialog, layout, 3D view. Records the size the
# import dialog computed for each file, and saves screenshots of the application's own windows.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @"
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
        using (var b = new Bitmap(r.R - r.L, r.B - r.T)) using (var g = Graphics.FromImage(b)) {
            var dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc); b.Save(path, ImageFormat.Png);
        }
    }
}
"@
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class FileDialog {
    const uint WM_SETTEXT = 0x000C, WM_COMMAND = 0x0111;
    [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr dlg, int id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, string l);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    public static bool Choose(IntPtr dialog, string path) {
        var outer = GetDlgItem(dialog, 1148);
        if (outer == IntPtr.Zero) return false;
        var combo = FindWindowEx(outer, IntPtr.Zero, "ComboBox", null);
        var edit = FindWindowEx(combo == IntPtr.Zero ? outer : combo, IntPtr.Zero, "Edit", null);
        if (edit == IntPtr.Zero) edit = outer;
        SendMessage(edit, WM_SETTEXT, IntPtr.Zero, path);
        return PostMessage(dialog, WM_COMMAND, new IntPtr(1), IntPtr.Zero);
    }
}
"@
$AE = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
function By($prop, $value) { New-Object System.Windows.Automation.PropertyCondition($prop, $value) }
function FindIn($root, $type, $name, $seconds = 8) {
    $cond = New-Object System.Windows.Automation.AndCondition((By $AE::ControlTypeProperty $type), (By $AE::NameProperty $name))
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) { $el = $root.FindFirst($TS::Descendants, $cond); if ($null -ne $el) { return $el }; Start-Sleep -Milliseconds 150 }
    throw "Not found: $name"
}
function Click($root, $name) { (FindIn $root $CT::Button $name).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Tab($root, $name) { (FindIn $root $CT::TabItem $name).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 500 }
function Shot($handle, $name) { [WindowShot]::Save([IntPtr]$handle, (Join-Path $OutDir "$name.png")) }
function ChildWindow($procId, $excludeHandle, $seconds = 240) {
    # Modal dialogs appear as separate top-level windows or children of the main window.
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $cond = New-Object System.Windows.Automation.AndCondition((By $AE::ControlTypeProperty $CT::Window), (By $AE::ProcessIdProperty $procId))
        foreach ($w in $AE::RootElement.FindAll($TS::Descendants, $cond)) {
            if ($w.Current.NativeWindowHandle -ne [int]$excludeHandle) { return $w }
        }
        Start-Sleep -Milliseconds 300
    }
    throw "No dialog appeared"
}
function TextById($root, $id) { $e = $root.FindFirst($TS::Descendants, (By $AE::AutomationIdProperty $id)); if ($e) { $e.Current.Name } else { "" } }

$p = Start-Process -FilePath $Exe -PassThru
try {
    $deadline = (Get-Date).AddSeconds(25)
    while ($p.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300; $p.Refresh() }
    $h = $p.MainWindowHandle; $win = $AE::FromHandle($h); Start-Sleep -Seconds 2

    $files = @(
        @{ File = "etc\3톤 프레스_re.STL"; Name = "press" },
        @{ File = "etc\작업테이블.STL"; Name = "table" },
        @{ File = "camera\Zivid 3.stl"; Name = "zivid" },
        @{ File = "camera\D555_SOLID_SOC.STEP"; Name = "d555" },
        @{ File = "etc\로봇\MG400\MG400-可外发3D模型-20240726.stp"; Name = "mg400" }
    )
    foreach ($f in $files) {
        Click $win "CAD 불러오기..."
        $open = ChildWindow $p.Id $h 15
        # The classic file dialog does not take values through UI Automation, so it gets standard window messages.
        Start-Sleep -Milliseconds 800
        if (-not [FileDialog]::Choose([IntPtr]$open.Current.NativeWindowHandle, (Join-Path $CadRoot $f.File))) { throw "File name box not found" }

        # Conversion of a large STEP file happens here, before the import dialog opens.
        $started = Get-Date
        Start-Sleep -Milliseconds 800
        $dialog = ChildWindow $p.Id $h 240
        $seconds = [int]((Get-Date) - $started).TotalSeconds
        Start-Sleep -Seconds 4
        $size = (TextById $dialog "RealSize") -replace "`n", " | "
        Write-Output ("{0}: {1}s -> {2}" -f $f.Name, $seconds, $size)
        Shot $dialog.Current.NativeWindowHandle ("import-" + $f.Name)
        Click $dialog "확인"
        Start-Sleep -Seconds 1
    }

    Click $win "전체 보기"
    Start-Sleep -Milliseconds 600
    Shot $h "layout-2d"
    Tab $win "3D 뷰"
    Start-Sleep -Seconds 8
    Shot $h "layout-3d"
    Tab $win "2D 배치"

    $title = $win.Current.Name
    Write-Output "title: $title"
}
finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force -Confirm:$false }
}
