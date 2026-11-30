param([int]$Pid_)
Add-Type @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class WinList {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
    [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    public struct RECT { public int L, T, R, B; }
    public static List<IntPtr> All() {
        var list = new List<IntPtr>();
        EnumWindows((h, l) => { list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
}
"@
foreach ($h in [WinList]::All()) {
    $p = 0; [WinList]::GetWindowThreadProcessId($h, [ref]$p) | Out-Null
    if ($p -ne $Pid_) { continue }
    $t = New-Object Text.StringBuilder 128; [WinList]::GetWindowText($h, $t, 128) | Out-Null
    $c = New-Object Text.StringBuilder 128; [WinList]::GetClassName($h, $c, 128) | Out-Null
    $r = New-Object WinList+RECT; [WinList]::GetWindowRect($h, [ref]$r) | Out-Null
    Write-Output ("hwnd=$h vis=" + [WinList]::IsWindowVisible($h) + " rect=" + $r.L + "," + $r.T + "," + ($r.R - $r.L) + "x" + ($r.B - $r.T) + " class=" + $c.ToString() + " title='" + $t.ToString() + "'")
}
