param([int]$Pid_, [int]$X, [int]$Y)
# Posts a left click (WM_LBUTTONDOWN/UP) directly to the WinUI
# DesktopChildSiteBridge HWND under the given top-level window, at
# bridge-client coordinates. The harness route for content clicks:
# SendInput reaches the top HWND but not the island's gesture
# routing; posted messages to the bridge do (the pass-6 technique).
Add-Type @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class BridgePost {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    public static List<IntPtr> Children(IntPtr parent) {
        var list = new List<IntPtr>();
        EnumChildWindows(parent, (h, l) => { list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
    public static string ClassOf(IntPtr h) {
        var sb = new StringBuilder(128); GetClassName(h, sb, 128); return sb.ToString();
    }
}
"@
$proc = Get-Process -Id $Pid_
$top = $proc.MainWindowHandle
$bridge = $null
foreach ($h in [BridgePost]::Children($top)) {
    if ([BridgePost]::ClassOf($h) -like "*DesktopChildSiteBridge*") { $bridge = $h; break }
}
if ($null -eq $bridge) { Write-Output "NO BRIDGE under $top"; exit 1 }
$lp = [IntPtr](($Y -shl 16) -bor ($X -band 0xFFFF))
[BridgePost]::PostMessage($bridge, 0x0201, [IntPtr]1, $lp) | Out-Null
Start-Sleep -Milliseconds 120
[BridgePost]::PostMessage($bridge, 0x0202, [IntPtr]0, $lp) | Out-Null
Write-Output "posted click to bridge $bridge at $X,$Y"
