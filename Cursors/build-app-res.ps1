# Compile Cursors\app.rc into the merged Win32 resource file
# (fmapp.res) that csc embeds in the exe. Invoked at build time by
# the FmEmbedExeResources target in FloatingMarkerWindows.csproj,
# with -ResDir pointing at the staging folder under obj\ where the
# target has already placed app.rc, crosshair.cur, blank.cur,
# appicon.ico (MAUI's resizetizer output) and app.manifest (the
# Windows App SDK's merged manifest). Fails the build loudly if
# rc.exe is missing or the compile fails: an exe without these
# resources has no working custom cursor, icon or manifest.
param([Parameter(Mandatory = $true)][string]$ResDir)
$ErrorActionPreference = 'Stop'
$rc = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin' -Recurse `
    -Filter rc.exe | Where-Object { $_.FullName -like '*\x64\*' } |
    Sort-Object FullName -Descending | Select-Object -First 1
if (-not $rc) { throw 'rc.exe not found (Windows SDK)' }
Push-Location $ResDir
try {
    & $rc.FullName /nologo /fo fmapp.res app.rc
    if ($LASTEXITCODE -ne 0) { throw "rc.exe failed: $LASTEXITCODE" }
} finally {
    Pop-Location
}
Get-Item (Join-Path $ResDir 'fmapp.res') | Select-Object FullName, Length
