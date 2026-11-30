#!/usr/bin/env python3
"""Generate the cursor resources for Floating Marker Windows.

Pass 10: the cursors live in the app EXE, not in a side DLL.
Outputs, next to this script:
  blank.cur     - 32x32, fully transparent, hotspot (16,16).
                  RT_GROUP_CURSOR id 218 in the exe. Empty under
                  BOTH cursor readings: the alpha channel is all
                  zero AND the classic AND/XOR mask pair reads
                  transparent (AND mask all ones, XOR all zero).
                  Pass 11: the first blank had an all-zero AND
                  mask, whose classic reading (AND=0, XOR=0) is
                  solid BLACK - it rendered as a 32x32 black
                  square wherever the mask path was used
                  (black-square diagnostic, 2026-11-30).
  crosshair.cur - 32x32, transparent except a crosshair.
                  RT_GROUP_CURSOR id 217 in the exe.
  app.rc        - the resource script the build compiles (rc.exe,
                  via Cursors/build-app-res.ps1, driven by the
                  FmEmbedExeResources target in the csproj) into the
                  merged Win32 resource the exe carries: the app
                  icon (MAUI's resizetizer .ico, group id 32512),
                  the merged app manifest (the Windows App SDK's
                  build output), the version info, and the two
                  cursor groups. appicon.ico and app.manifest are
                  staged next to the .rc by the build target; they
                  are build products, not sources.

Why ids 217/218, and why the exe: the WinRT cursor loader
(InputDesktopResourceCursor.CreateFromModule) returns built-in
cursors for resource ids in the [100, 118] band (pass 9's 101/102
loaded as I-beam/hourglass — WindowsAppSDK Discussion #2722), and
for out-of-band ids in a SIDE DLL it throws 0x80070716 (resource
name not found) even though plain Win32 LoadCursor reads that DLL
fine. Out-of-band ids embedded in the app module itself load and
display as themselves (framework spike, 2026-11-29/30; research/
custom-cursor-issue.md in the repo). Never assign a cursor id in
[100, 118] here, and never move these resources out of the exe.

The crosshair's pixels are generated here, never hand-drawn, so
they are exact by construction:
  - line pixels: the horizontal arm on row 16, columns 4..28, and
    the vertical arm on column 16, rows 4..28. Arm tips sit 12 px
    either side of the centre, so the arm-to-arm span (tip centre
    to tip centre) is 24 px and the span's centre is column/row 16.
  - halo pixels: a 3 px band around each arm (rows/cols 15..17
    along the arm's length), white at alpha 170, under the line.
  - line colour: RGB (90,90,96) at alpha 235 - the same mid-grey
    the pass-8 canvas-drawn crosshair used, so the OS crosshair
    and the drawn fallback read identically.
  - hotspot (16,16): the crosshair's centre IS the pointer point.
The script re-reads the .cur files it wrote and prints the
measured span / centre / hotspot, so a build log carries the
resource proof. Exits non-zero if a measurement is off target.
"""

import struct
import sys
from pathlib import Path

SIZE = 32
HOTSPOT = (16, 16)
ARM = 12                      # px from centre to each arm tip
LINE_RGB = (90, 90, 96)       # mid-grey, as the drawn crosshair
LINE_A = 235
HALO_RGB = (255, 255, 255)
HALO_A = 170

CROSSHAIR_ID = 217
BLANK_ID = 218

OUT = Path(__file__).resolve().parent


def blank_pixel(x, y):
    return (0, 0, 0, 0)       # B, G, R, A


def crosshair_pixel(x, y):
    cx, cy = HOTSPOT
    on_h = y == cy and cx - ARM <= x <= cx + ARM
    on_v = x == cx and cy - ARM <= y <= cy + ARM
    if on_h or on_v:
        r, g, b = LINE_RGB
        return (b, g, r, LINE_A)
    halo_h = cy - 1 <= y <= cy + 1 and cx - ARM <= x <= cx + ARM
    halo_v = cx - 1 <= x <= cx + 1 and cy - ARM <= y <= cy + ARM
    if halo_h or halo_v:
        r, g, b = HALO_RGB
        return (b, g, r, HALO_A)
    return (0, 0, 0, 0)


def write_cur(path, pixel_fn, and_fill=0):
    """Write a single-image .cur: ICONDIR + entry + DIB image.

    The image is a BITMAPINFOHEADER (height doubled, XOR + AND)
    followed by the XOR mask (32 bpp BGRA, bottom-up) and a 1 bpp
    AND mask filled with `and_fill` bytes. The crosshair keeps
    and_fill=0 (its alpha channel rules transparency, as before).
    The blank is written with and_fill=0xFF so the classic mask
    reading is transparent too: display = (screen AND and_bit)
    XOR xor_bit, so AND=1 / XOR=0 leaves the screen untouched,
    while AND=0 / XOR=0 forces black (pass 11).
    """
    xor = bytearray()
    for y in range(SIZE - 1, -1, -1):          # bottom-up rows
        for x in range(SIZE):
            xor += bytes(pixel_fn(x, y))
    and_mask = bytes([and_fill]) * ((SIZE // 8) * SIZE)  # 32 rows x 4 B
    header = struct.pack(
        "<IiiHHIIiiII",
        40, SIZE, SIZE * 2, 1, 32, 0, len(xor) + len(and_mask),
        0, 0, 0, 0)
    image = header + bytes(xor) + and_mask
    icondir = struct.pack("<HHH", 0, 2, 1)
    entry = struct.pack(
        "<BBBBHHII",
        SIZE, SIZE, 0, 0, HOTSPOT[0], HOTSPOT[1], len(image),
        len(icondir) + 16)
    path.write_bytes(icondir + entry + image)
    return len(icondir) + len(entry) + len(image)


def measure(path):
    """Re-read a .cur and report hotspot, line span and centre."""
    data = path.read_bytes()
    reserved, typ, count = struct.unpack_from("<HHH", data, 0)
    assert (reserved, typ, count) == (0, 2, 1), "not a .cur"
    w, h, _cc, _res, hsx, hsy, _bytes, off = struct.unpack_from(
        "<BBBBHHII", data, 6)
    hdr = off
    _sz, iw, ih = struct.unpack_from("<Iii", data, hdr)
    xor_off = hdr + 40
    line = []          # (x, y) top-down pixels carrying the line alpha
    for row in range(SIZE):
        y = SIZE - 1 - row                     # file rows are bottom-up
        for x in range(SIZE):
            a = data[xor_off + (row * SIZE + x) * 4 + 3]
            if a == LINE_A:
                line.append((x, y))
    if line:
        xs = [p[0] for p in line]
        ys = [p[1] for p in line]
        span = (max(xs) - min(xs), max(ys) - min(ys))
        centre = ((min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2)
    else:
        span, centre = None, None
    return {
        "entry_size": (w, h), "hotspot": (hsx, hsy),
        "dib": (iw, ih), "line_span": span, "line_centre": centre,
        "line_pixels": len(line),
    }


def verify_blank(path):
    """Assert the blank is empty under BOTH cursor readings.

    Alpha reading: every XOR pixel is (0,0,0,0) - alpha zero and
    colour zero. Classic mask reading: every AND bit is 1 and
    every XOR bit is 0, so (screen AND 1) XOR 0 = screen, i.e.
    transparent. (The XOR mask of a 32 bpp cursor doubles as the
    classic colour plane: its per-pixel bit in the monochrome
    reading is the colour value, here all zero.) Reads the built
    bytes back; returns a list of failure strings (empty = pass).
    """
    data = path.read_bytes()
    _r, _t, _c = struct.unpack_from("<HHH", data, 0)
    _w, _h, _cc, _res, _hx, _hy, _bytes, off = struct.unpack_from(
        "<BBBBHHII", data, 6)
    xor_off = off + 40
    xor_len = SIZE * SIZE * 4
    xor = data[xor_off:xor_off + xor_len]
    and_mask = data[xor_off + xor_len:xor_off + xor_len
                    + (SIZE // 8) * SIZE]
    fails = []
    if any(xor):
        fails.append("blank XOR mask is not all zero "
                     "(alpha/colour reading not empty)")
    if len(and_mask) != (SIZE // 8) * SIZE or any(
            b != 0xFF for b in and_mask):
        fails.append("blank AND mask is not all ones "
                     "(classic mask reading not transparent)")
    return fails


APP_RC = """// Application Win32 resources for Floating Marker Windows
// (pass 10). Generated by build_cursor_resources.py; do not edit
// by hand - edit the generator.
//
// Compiled at build time by the FmEmbedExeResources target in
// FloatingMarkerWindows.csproj (rc.exe via build-app-res.ps1)
// into the one merged Win32 resource file csc embeds in the exe,
// replacing the icon + manifest csc would otherwise embed on its
// own (they conflict: CS1564/CS1565). Contents:
//   - the app icon: MAUI's own resizetizer-generated appicon.ico
//     (from Resources/AppIcon), staged here by the build target
//     under the same group id csc used (32512);
//   - RT_MANIFEST id 1: the merged app manifest the Windows App
//     SDK build produces (CreateWinRTRegistration), staged here
//     by the build target - the registration-free WinRT entries
//     in it are load-bearing, do not substitute the source
//     Platforms/Windows/app.manifest;
//   - the version info csc would have generated from the
//     assembly attributes (keep FILEVERSION/PRODUCTVERSION in
//     step with the csproj version properties);
//   - the cursor groups at ids 217 (crosshair) and 218 (blank).
//     Ids in [100, 118] are returned as built-in cursors by the
//     WinRT cursor loader - never use them (see the generator's
//     docstring and research/custom-cursor-issue.md).
LANGUAGE 0x00, 0x00
32512 ICON "appicon.ico"
217 CURSOR "crosshair.cur"
218 CURSOR "blank.cur"
1 24 "app.manifest"
1 VERSIONINFO
 FILEVERSION 1,0,0,0
 PRODUCTVERSION 1,0,0,0
 FILEOS 0x40004
 FILETYPE 0x1
BEGIN
    BLOCK "StringFileInfo"
    BEGIN
        BLOCK "000004b0"
        BEGIN
            VALUE "CompanyName", "FloatingMarkerWindows\\0"
            VALUE "FileDescription", "FloatingMarkerWindows\\0"
            VALUE "FileVersion", "1.0.0.0\\0"
            VALUE "InternalName", "FloatingMarkerWindows.dll\\0"
            VALUE "LegalCopyright", "\\0"
            VALUE "OriginalFilename", "FloatingMarkerWindows.dll\\0"
            VALUE "ProductName", "FloatingMarkerWindows\\0"
            VALUE "ProductVersion", "1.0\\0"
        END
    END
    BLOCK "VarFileInfo"
    BEGIN
        VALUE "Translation", 0x0000, 1200
    END
END
LANGUAGE 0x09, 0x01
217 CURSOR "crosshair.cur"
218 CURSOR "blank.cur"
"""


def main():
    write_cur(OUT / "blank.cur", blank_pixel, and_fill=0xFF)
    write_cur(OUT / "crosshair.cur", crosshair_pixel)
    (OUT / "app.rc").write_text(APP_RC, encoding="ascii")

    ok = True
    for name in ("blank.cur", "crosshair.cur"):
        m = measure(OUT / name)
        print(f"{name}: entry {m['entry_size']}, dib {m['dib']}, "
              f"hotspot {m['hotspot']}, line pixels "
              f"{m['line_pixels']}, span {m['line_span']}, "
              f"centre {m['line_centre']}")
        if m["hotspot"] != HOTSPOT or m["dib"] != (SIZE, SIZE * 2):
            ok = False
    m = measure(OUT / "crosshair.cur")
    if m["line_span"] != (24, 24) or m["line_centre"] != (16.0, 16.0):
        print("FAIL: crosshair span/centre off target "
              "(want span (24, 24), centre (16.0, 16.0))")
        ok = False
    if measure(OUT / "blank.cur")["line_pixels"] != 0:
        print("FAIL: blank cursor carries line pixels")
        ok = False
    for fail in verify_blank(OUT / "blank.cur"):
        print(f"FAIL: {fail}")
        ok = False
    if ok:
        print("blank.cur: empty under alpha AND classic mask "
              "readings (XOR all zero, AND mask all ones)")
    print("cursor resources OK" if ok else "cursor resources FAILED")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
