# fm-state-matrix.ps1 — the Floating Marker app's arrangement
# state matrix, asserted on measured boxes (UI Automation rects +
# Win32 window rects), never on screenshots. Supersedes the
# pass-3 fm-layout-assert.ps1 (not preserved) with one script that
# walks the whole shell: launch defaults, the three interior
# drawers, the edge-square rail + section panel, the keyboard's
# interior/exterior placements, and the custom window chrome.
#
# Usage (on the rig, in the interactive session):
#   powershell -ExecutionPolicy Bypass -File fm-state-matrix.ps1 [-Exe <path>] [-KeepOpen]
# Default Exe: the staging build C:\dev\FmStage\...\FloatingMarkerWindows.exe
#
# Exit codes: 0 = all assertions pass; 1 = assertion failures;
# 2 = aborted (could not hold the foreground — the desktop is in
# use; the matrix never sends input into another app's windows).
#
# Driving routes are the ones proven in stages 1-4: keys and
# coordinate taps via SendInput (the app must be foreground),
# caption buttons via posted WM_NCLBUTTONDOWN/UP (synthetic-input
# press completion through the non-client sink is unreliable),
# window moves via SetWindowPos.

param(
    [string]$Exe = "C:\dev\FmStage\bin\Debug\net10.0-windows10.0.19041.0\win-x64\FloatingMarkerWindows.exe",
    [switch]$KeepOpen
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class Mx {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int idx);
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public InputUnion U; }
    [StructLayout(LayoutKind.Explicit)] public struct InputUnion {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT {
        public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT {
        public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo;
    }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    public static void Key(ushort vk) {
        var down = new INPUT { type = 1, U = new InputUnion { ki = new KEYBDINPUT { wVk = vk } } };
        var up = new INPUT { type = 1, U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = 2 } } };
        SendInput(2, new[] { down, up }, Marshal.SizeOf(typeof(INPUT)));
    }
    public static void Tap(int x, int y) {
        int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
        int ax = (int)((x * 65535.0) / Math.Max(1, w - 1));
        int ay = (int)((y * 65535.0) / Math.Max(1, h - 1));
        var move = new INPUT { type = 0, U = new InputUnion { mi = new MOUSEINPUT {
            dx = ax, dy = ay, dwFlags = 0x0001 | 0x8000 } } };
        var down = new INPUT { type = 0, U = new InputUnion { mi = new MOUSEINPUT {
            dx = ax, dy = ay, dwFlags = 0x0002 | 0x8000 } } };
        var up = new INPUT { type = 0, U = new InputUnion { mi = new MOUSEINPUT {
            dx = ax, dy = ay, dwFlags = 0x0004 | 0x8000 } } };
        SendInput(1, new[] { move }, Marshal.SizeOf(typeof(INPUT)));
        System.Threading.Thread.Sleep(120);
        SendInput(1, new[] { down }, Marshal.SizeOf(typeof(INPUT)));
        System.Threading.Thread.Sleep(120);
        SendInput(1, new[] { up }, Marshal.SizeOf(typeof(INPUT)));
    }
    public static void PostNc(IntPtr hwnd, int hit, int sx, int sy) {
        var lp = (IntPtr)((sy << 16) | (sx & 0xFFFF));
        PostMessage(hwnd, 0x00A1, (IntPtr)hit, lp);
        System.Threading.Thread.Sleep(200);
        PostMessage(hwnd, 0x00A2, (IntPtr)hit, lp);
    }
}
"@

$script:Pass = 0
$script:Fail = 0
function Assert([string]$Name, [bool]$Ok, [string]$Detail = "") {
    if ($Ok) { $script:Pass++; Write-Output "PASS  $Name" }
    else { $script:Fail++; Write-Output "FAIL  $Name  $Detail" }
}
function Find-ById([int]$Pid_, [string]$Id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $Pid_)
    $els = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants, $cond)
    foreach ($e in $els) { if ($e.Current.AutomationId -eq $Id) { return $e } }
    return $null
}
function Rect-Of($El) {
    if ($null -eq $El) { return $null }
    $r = $El.Current.BoundingRectangle
    return @{ X = [int]$r.X; Y = [int]$r.Y; W = [int]$r.Width; H = [int]$r.Height }
}
function Assert-Rect([string]$Name, $Rect, [int]$X, [int]$Y, [int]$W, [int]$H, [int]$Tol = 3) {
    if ($null -eq $Rect) { Assert $Name $false "no box"; return }
    $ok = [Math]::Abs($Rect.X - $X) -le $Tol -and [Math]::Abs($Rect.Y - $Y) -le $Tol -and
          [Math]::Abs($Rect.W - $W) -le $Tol -and [Math]::Abs($Rect.H - $H) -le $Tol
    Assert $Name $ok "got $($Rect.X),$($Rect.Y) $($Rect.W)x$($Rect.H), want $X,$Y ${W}x$H"
}
function Wait-For([scriptblock]$Cond, [double]$TimeoutSec = 3) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        if (& $Cond) { return $true }
        Start-Sleep -Milliseconds 250
    }
    return (& $Cond)
}
function Top-Windows([int]$Pid_) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $Pid_)
    $els = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
        [System.Windows.Automation.TreeScope]::Children, $cond)
    $out = @()
    foreach ($e in $els) {
        $out += @{ Name = $e.Current.Name; Hwnd = [IntPtr]$e.Current.NativeWindowHandle;
                   Rect = Rect-Of $e }
    }
    return $out
}

# ---------- launch ----------
$proc = Start-Process -FilePath $Exe -PassThru
$Pid_ = $proc.Id
Write-Output "matrix: pid $Pid_"
try {
    $doc = $null
    $ready = Wait-For {
        $w = @(Top-Windows $Pid_ | Where-Object { $_.Name -like "*Floating Marker*" -and $_.Name -notlike "*Settings*" })
        if ($w) { $script:doc = $w[0]; return $true }
        return $false
    } 15
    if (-not $ready) { throw "document window did not appear" }
    $hwnd = $doc.Hwnd

    # Foreground discipline: never drive another app's windows.
    [Mx]::SetForegroundWindow($hwnd) | Out-Null
    Start-Sleep -Milliseconds 600
    if ([Mx]::GetForegroundWindow() -ne $hwnd) {
        [Mx]::ShowWindow($hwnd, 9) | Out-Null
        [Mx]::SetForegroundWindow($hwnd) | Out-Null
        Start-Sleep -Milliseconds 600
    }
    if ([Mx]::GetForegroundWindow() -ne $hwnd) {
        Write-Output "ABORT: could not bring the app to the foreground (desktop in use)"
        exit 2
    }
    function Guard-Foreground {
        if ([Mx]::GetForegroundWindow() -ne $hwnd) {
            [Mx]::SetForegroundWindow($hwnd) | Out-Null
            Start-Sleep -Milliseconds 500
        }
        if ([Mx]::GetForegroundWindow() -ne $hwnd) {
            Write-Output "ABORT: foreground lost mid-run (desktop in use)"
            exit 2
        }
    }

    # ---------- S0: launch defaults (laptop arrangement) ----------
    Assert-Rect "S0 doc window" $doc.Rect 8 170 1150 690 2
    $wins = @(Top-Windows $Pid_)
    Assert "S0 Marker Settings floater open" (@($wins | Where-Object Name -eq "Marker Settings").Count -eq 1)
    Assert "S0 Drawing Settings floater NOT open" (@($wins | Where-Object Name -eq "Drawing Settings").Count -eq 0)
    Assert-Rect "S0 Ink drawer" (Rect-Of (Find-ById $Pid_ "InkTrayDrawer")) 23 231 1120 182
    Assert-Rect "S0 Layers drawer" (Rect-Of (Find-ById $Pid_ "LayersDrawer")) 851 231 292 252
    Assert-Rect "S0 Keyboard drawer" (Rect-Of (Find-ById $Pid_ "KeyboardDrawer")) 15 657 1136 196
    $railCount = 0
    foreach ($k in @("Snapping","Grid","LineBowing","CornerRounding","ShadingShapes","ShapeKeys",
                     "Perspective","DrawingDocument","NoisingOfLines","AnchorPoints","LoadedObject",
                     "LiveCombinatorics","LiveReplication","BSpline","PaletteKeysExtra","StatusMessages","Debug")) {
        if (Find-ById $Pid_ "RailSquare$k") { $railCount++ }
    }
    Assert "S0 rail has 17 squares" ($railCount -eq 17) "found $railCount"
    Assert-Rect "S0 first rail square" (Rect-Of (Find-ById $Pid_ "RailSquareSnapping")) 1104 229 38 30 2
    $lastSq = Rect-Of (Find-ById $Pid_ "RailSquareDebug")
    Assert "S0 last rail square inside canvas" ($null -ne $lastSq -and ($lastSq.Y + $lastSq.H) -le 853) "bottom $($lastSq.Y + $lastSq.H)"
    Assert "S0 section panel closed (no box)" ($null -eq (Find-ById $Pid_ "SectionPanelScroll"))

    # ---------- S1: drawers via J/K/L ----------
    Guard-Foreground
    [Mx]::Key(0x4A); Assert "S1 J closes Ink" (Wait-For { $null -eq (Find-ById $Pid_ "InkTrayDrawer") })
    [Mx]::Key(0x4B); Assert "S1 K closes Keyboard" (Wait-For { $null -eq (Find-ById $Pid_ "KeyboardDrawer") })
    [Mx]::Key(0x4C); Assert "S1 L closes Layers" (Wait-For { $null -eq (Find-ById $Pid_ "LayersDrawer") })
    [Mx]::Key(0x4A); [Mx]::Key(0x4B); [Mx]::Key(0x4C)
    Assert "S1 J/K/L reopen all drawers" (Wait-For {
        (Find-ById $Pid_ "InkTrayDrawer") -and (Find-ById $Pid_ "KeyboardDrawer") -and (Find-ById $Pid_ "LayersDrawer") })
    Assert-Rect "S1 Ink drawer back at its box" (Rect-Of (Find-ById $Pid_ "InkTrayDrawer")) 23 231 1120 182

    # ---------- S2: rail + section panel ----------
    Guard-Foreground
    $sq = Rect-Of (Find-ById $Pid_ "RailSquareGrid")
    [Mx]::Tap($sq.X + 19, $sq.Y + 15)
    Assert "S2 panel opens on Grid square" (Wait-For { $null -ne (Find-ById $Pid_ "SectionPanelScroll") })
    $panel = Rect-Of (Find-ById $Pid_ "SectionPanelScroll")
    Assert "S2 panel right edge left of rail" ($null -ne $panel -and [Math]::Abs(($panel.X + $panel.W) - 1100) -le 3) "right $($panel.X + $panel.W)"
    Assert "S2 panel holds SectionGrid" ($null -ne (Find-ById $Pid_ "SectionGrid"))
    $titleEl = Find-ById $Pid_ "SectionPanelTitle"
    Assert "S2 panel title is GRID" ($null -ne $titleEl -and $titleEl.Current.Name -eq "GRID")
    $sq = Rect-Of (Find-ById $Pid_ "RailSquareSnapping")
    [Mx]::Tap($sq.X + 19, $sq.Y + 15)
    Assert "S2 switching square swaps the card" (Wait-For {
        ($null -ne (Find-ById $Pid_ "SectionSnapping")) -and ($null -eq (Find-ById $Pid_ "SectionGrid")) })
    $sq = Rect-Of (Find-ById $Pid_ "RailSquareSnapping")
    [Mx]::Tap($sq.X + 19, $sq.Y + 15)
    Assert "S2 same square closes the panel" (Wait-For { $null -eq (Find-ById $Pid_ "SectionPanelScroll") })

    # ---------- S3: keyboard exterior ----------
    Guard-Foreground
    $kd = Rect-Of (Find-ById $Pid_ "KeyboardDrawer")
    [Mx]::Tap($kd.X + 768, $kd.Y + 39)   # drawn placement key (grid origin + (768,27); grid is centred +12 in the drawer)
    Assert "S3 placement key moves panel out" (Wait-For { $null -eq (Find-ById $Pid_ "KeyboardDrawer") })
    $kb = @(Top-Windows $Pid_ | Where-Object { $_.Name -eq "Keyboard Panel" })[0]
    Assert "S3 exterior window exists" ($null -ne $kb)
    Assert-Rect "S3 exterior flush under doc" $kb.Rect 8 860 1150 210 2
    [Mx]::SetWindowPos($hwnd, [IntPtr]::Zero, 108, 230, 0, 0, 0x0015) | Out-Null
    Assert "S3 exterior follows doc move" (Wait-For {
        $k = @(Top-Windows $Pid_ | Where-Object { $_.Name -eq "Keyboard Panel" })[0]
        $k -and $k.Rect.X -eq 108 -and $k.Rect.Y -eq 920 })
    [Mx]::SetWindowPos($hwnd, [IntPtr]::Zero, 8, 170, 0, 0, 0x0015) | Out-Null
    Assert "S3 exterior follows doc back" (Wait-For {
        $k = @(Top-Windows $Pid_ | Where-Object { $_.Name -eq "Keyboard Panel" })[0]
        $k -and $k.Rect.X -eq 8 -and $k.Rect.Y -eq 860 })
    $kb = @(Top-Windows $Pid_ | Where-Object { $_.Name -eq "Keyboard Panel" })[0]
    [Mx]::Tap($kb.Rect.X + 768, $kb.Rect.Y + 46)   # placement key, exterior host (grid centred +19 in 210)
    Assert "S3 placement key brings panel back in" (Wait-For { $null -ne (Find-ById $Pid_ "KeyboardDrawer") })
    Assert "S3 exterior window hidden again" (Wait-For { -not [Mx]::IsWindowVisible($kb.Hwnd) })

    # ---------- S4: window chrome ----------
    [Mx]::PostNc($hwnd, 9, 1082, 200)   # HTMAXBUTTON at the drawn max button's centre
    Assert "S4 max button maximises" (Wait-For { [Mx]::IsZoomed($hwnd) })
    $docMax = @(Top-Windows $Pid_ | Where-Object { $_.Hwnd -eq $hwnd })[0]
    Assert-Rect "S4 maximised to the work area" $docMax.Rect 0 0 1920 1032 2
    # The caption buttons ride the band's right edge: maximised,
    # the restore button's centre is at (1844,30), not at its
    # restored-state position. (A posted NC restore after a posted
    # NC maximise does not take; the tap through the sink does.)
    [Mx]::Tap(1844, 30)
    Assert "S4 max button restores" (Wait-For { -not [Mx]::IsZoomed($hwnd) })
    $docBack = @(Top-Windows $Pid_ | Where-Object { $_.Hwnd -eq $hwnd })[0]
    Assert-Rect "S4 restored exactly" $docBack.Rect 8 170 1150 690 2
    [Mx]::PostNc($hwnd, 8, 1036, 200)   # HTMINBUTTON
    Assert "S4 min button minimises" (Wait-For { [Mx]::IsIconic($hwnd) })
    [Mx]::ShowWindow($hwnd, 9) | Out-Null
    Assert "S4 restore from minimise" (Wait-For { -not [Mx]::IsIconic($hwnd) })

    Write-Output "matrix: $($script:Pass) passed, $($script:Fail) failed"
    if ($script:Fail -gt 0) { exit 1 }
    exit 0
}
finally {
    if (-not $KeepOpen) {
        Stop-Process -Id $Pid_ -Force -ErrorAction SilentlyContinue
    }
}
