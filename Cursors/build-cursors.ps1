# Build CursorResources.dll (resource-only) from cursors.rc.
# Run on the rig from this folder:
#   powershell -NoProfile -ExecutionPolicy Bypass -File build-cursors.ps1
# Steps: build_cursor_resources.py regenerates the .cur files and
# cursors.rc (and verifies their pixels); rc.exe compiles the .rc;
# link.exe /DLL /NOENTRY links the .res into the DLL one level up,
# next to FloatingMarkerWindows.csproj, which copies it to the app
# output as a None item. The DLL is checked in; rebuild it whenever
# a cursor is added or a cursor's pixels change.
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $here

python build_cursor_resources.py
if ($LASTEXITCODE -ne 0) { throw 'cursor resource generation failed' }

$rc = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin' -Recurse `
    -Filter rc.exe | Where-Object { $_.FullName -like '*\x64\*' } |
    Sort-Object FullName -Descending | Select-Object -First 1
if (-not $rc) { throw 'rc.exe not found' }
$link = Get-ChildItem 'C:\Program Files\Microsoft Visual Studio' -Recurse `
    -Filter link.exe | Where-Object { $_.FullName -like '*\Hostx64\x64\*' } |
    Select-Object -First 1
if (-not $link) { throw 'link.exe not found' }

& $rc.FullName /nologo /fo cursors.res cursors.rc
if ($LASTEXITCODE -ne 0) { throw 'rc failed' }
& $link.FullName /DLL /NOENTRY /MACHINE:X64 `
    /OUT:..\CursorResources.dll cursors.res
if ($LASTEXITCODE -ne 0) { throw 'link failed' }
Get-Item ..\CursorResources.dll | Select-Object FullName, Length
