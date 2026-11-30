param([int]$X, [int]$Y)
Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class WhatsAt {
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
    [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    public struct POINT { public int X, Y; }
    public static string Describe(IntPtr h) {
        uint p; GetWindowThreadProcessId(h, out p);
        var t = new StringBuilder(128); GetWindowText(h, t, 128);
        var c = new StringBuilder(128); GetClassName(h, c, 128);
        return "hwnd=" + h + " pid=" + p + " class=" + c + " title='" + t + "'";
    }
}
"@
$pt = New-Object WhatsAt+POINT; $pt.X = $X; $pt.Y = $Y
Write-Output ("at $X,$Y -> " + [WhatsAt]::Describe([WhatsAt]::WindowFromPoint($pt)))
Write-Output ("foreground -> " + [WhatsAt]::Describe([WhatsAt]::GetForegroundWindow()))
$cur = New-Object WhatsAt+POINT; [WhatsAt]::GetCursorPos([ref]$cur) | Out-Null
Write-Output ("cursor at " + $cur.X + "," + $cur.Y)
