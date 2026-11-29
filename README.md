# Floating Marker for Windows

A Windows build of Floating Marker: a pure-canvas drawing document
window with FM's integrated layout — a titlebar band carrying live
status and drawer chips, three interior drawers (Ink Tray, Layers,
Keyboard Panel), and the Marker Settings and Drawing Settings panels
as floating windows. Built with .NET MAUI and SkiaSharp; input is
key-click first — one handler serves physical keys and the on-screen
Keyboard Panel alike.

Current state: first pass — the integrated shell. The document
window, drawers, key-click routing and a key-moved crosshair cursor
are in; stroke geometry and .fmkr load/save are not yet.

## Build

Requires the .NET 10 SDK (see global.json) and the maui-windows
workload.

```
dotnet workload install maui-windows
dotnet build -c Debug
```

The executable lands in
`bin\Debug\net10.0-windows10.0.19041.0\win-x64\FloatingMarkerWindows.exe`.
