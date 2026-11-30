# Research: The Custom Cursor Issue

Status: RESOLVED 2026-11-30 — hypothesis confirmed with a refinement
(see §7); full measurements in FM-Framework-Spike-Comparison.md
First recorded: 2026-11-29
Scope: Floating Marker Windows (.NET MAUI on Windows / WinUI 3 hosting),
the document-window canvas cursor.

## 1. What we need

Floating Marker's canvas has no ordinary pointer. The acting point is
marked by a **crosshair** — a fixed-size, screen-space reference centred
on the point — with the brush tip drawn around it. The user's design
decision (2026-11-29): the crosshair should be the operating-system
cursor itself (the icon the cursor carries), rendered by the OS on top
of the drawn brush tip; when the crosshair is toggled off, the cursor
over the canvas should be blank (hidden), with the tip still drawn.

That requires two things of the framework:

1. A **custom cursor** (a crosshair image we generate at build time:
   32×32, hotspot (16,16), 24 px arm-to-arm span) displayed *as itself*
   over the canvas.
2. A **blank cursor** displayed as truly blank over the canvas.

Both fail in the current setup, in a specific and measurable way (§3).

**Resolution (2026-11-30):** both now work in the existing MAUI
app when the cursor resources use out-of-band ids embedded in the
app module itself (§7). The failure above was real; its cause was
not the hosting layer.

## 2. Environment

- .NET MAUI (net10.0-windows10.0.19041.0), unpackaged, on Windows 11.
  MAUI hosts its content in a WinUI 3 window; the XAML content lives
  under a `DesktopChildSiteBridge` child HWND (the "island" in what
  follows).
- Windows App SDK 1.8 (as installed with the toolchain on the rig).
- Cursor resources: generated programmatically
  (`app/Cursors/build_cursor_resources.py`) into a resource-only DLL,
  `CursorResources.dll`: id **101** = blank (fully transparent),
  id **102** = crosshair. The resources are byte-verified: parsing the
  DLL back gives the crosshair at span 24×24, hotspot (16,16),
  141 opaque px; the blank at 0 opaque px. Plain Win32 `LoadCursor`
  from the DLL returns the same correct images.

## 3. Measured symptom

The displayed cursor is sampled with `GetCursorInfo` +
`DrawIconEx` on the returned handle — a method the user's own eyes
have since confirmed reads the glyph actually on screen (see the
timeline in §5).

| Cursor the app applies over the canvas | What is displayed |
|---|---|
| Crosshair (resource 102, via island cursor slot) | **Hourglass** (13×22) — from the first sample, stable ≥ 60 s |
| Blank (resource 101, via island cursor slot) | **I-beam** (7×16) — a text cursor, not blank |
| System Arrow (off canvas) | The standard arrow, correct |

Handles are stable per state and agree between an external sampler
and the app's own in-process sampler (Crosshair state `0x2711269`,
Blank state `0x1031169`, Arrow `0x10003` in the diagnostic run).

**Not a busy-window artefact:** in the hourglass state the window
answered `SendMessageTimeout(WM_NULL)` in 0–8 ms and used ≈ 1.2 % of
one core. Windows is not substituting a wait cursor for an
unresponsive app; the hourglass *is* the displayed cursor's image.

## 4. Routes tried, in order

1. **Win32 `SetCursor` with a runtime-created `HCURSOR`** (passes 6–7):
   applied from the pointer poll and from `WM_SETCURSOR` subclasses on
   the bridge HWND and the top window. The framework re-asserts its
   own cursor; a created tip cursor matched the current cursor only
   transiently (measured via `GetCursorInfo`).
2. **`FrameworkElement.ProtectedCursor`** (pass 8): the property is
   protected by design; set by reflection on the canvas platform view
   with verified readback. Measured *not to govern* this island: a
   Cross cursor set there still sampled as the standard arrow.
3. **ContentIsland `InputPointerSource.Cursor`** (passes 8–9): the
   operative slot — the only route that changed the displayed cursor
   at all. With `InputDesktopResourceCursor.CreateFromModule(
   CursorResources.dll, id)` values it produced the substitutions in
   §3 (blank → I-beam, crosshair → hourglass). With a system shape
   (`InputSystemCursorShape.Cross`) the island *did* display a cross
   in pass-8 testing, so the slot works for system cursors; the
   failure is specific to resource cursors as loaded here.
4. **Cursor management system** (pass 9): the above slot, organised
   behind a `CursorManager` with a named registry
   (None / Blank / Crosshair / Arrow), re-asserted from the pointer
   poll. The management layer works as designed; the glyphs it
   delivers are substituted downstream (§3).

Related, separately measured: **physical mouse messages are not
delivered** to the bridge HWND in usable quantity either (2
`WM_MOUSEMOVE` in a full physical session, both at startup; keys
arrive normally). Mouse steering therefore runs on a 16 ms
`GetCursorPos` poll, which works and is not implicated in the cursor
glyph problem (CPU and responsiveness above).

## 5. Timeline

- Pass 6: runtime `HCURSOR` tip cursor claimed on harness evidence
  (posted messages); physical mouse later proved it undelivered.
- Pass 7: polling steering built and proven; `SetCursor` tip measured
  not to hold; drawn tip outline adopted over the canvas.
- Pass 8: hide-and-draw adopted by user decision. Blank resource
  cursor via the island slot; handle evidence read as "hidden".
  (In retrospect the displayed glyph in that state is the I-beam
  of §3 — the handle was the blank's handle-class, the image was
  never captured in that pass.)
- Pass 9: crosshair as a real cursor resource + `CursorManager`.
  `DrawIconEx` of the live handle showed hourglass (Crosshair state)
  and I-beam (Blank state); reported as an unproven "proxy mismatch"
  caveat.
- 2026-11-29 23:10–23:18: the user, using the restarted app,
  reported an hourglass and "a text cursor as I draw". A dedicated
  diagnostic run (fresh restart, 29 captures over all states)
  reproduced both glyphs in the same states the user named —
  settling that the captures are the screen, not a proxy.

## 6. What the web says (researched 2026-11-29, after the fact)

The passes above were built on local measurement only; the claim
"a custom cursor does not reach the screen through this hosting
layer" was stated from that evidence alone and is broader than the
evidence. The subsequent web check found:

- **MAUI has no cursor API.** dotnet/maui issue #4552, "Custom Cursor
  when hovering over View on Desktop" (2022), is the standing feature
  request. Microsoft Q&A's recommended route for MAUI-on-Windows is
  the same reflection-on-`ProtectedCursor` workaround tried in §4.2.
- **MAUI-on-Windows has its own recorded cursor bugs** — e.g.
  dotnet/maui #19661 (wait cursor over a freshly loaded app) and
  #22784 (wrong cursor in a band at the top of the window, per
  GnollHack's MAUI known-issues wiki).
- **A Windows App SDK discussion (#2722, "How to create a custom
  cursor?") documents this exact symptom in WinUI custom cursors:**
  resource IDs in the range **[100, 118]** load *built-in standard
  cursors* instead of the custom resource — varying the ID in that
  range cycles through different stock glyphs. The fix reported
  there: use a resource ID **outside** the 1xx range (the poster
  used 217) and load via `InputDesktopResourceCursor.CreateFromModule`
  naming the module that contains the resource — "the cursor now
  shows as expected."

## 7. Leading hypothesis and the test in progress

Our resource IDs are **101 and 102 — inside the [100, 118] band.**
Blank → I-beam and Crosshair → hourglass is precisely the
substitution pattern the discussion describes, and it explains why
plain Win32 `LoadCursor` (which does not go through that loading
path) returned the correct images from the same DLL.

Hypothesis: **the glyph substitution is a resource-ID collision in
the WinRT cursor-loading path, not a MAUI hosting-layer failure.**
The hosting-layer conclusion of passes 8–9 may have been a
misattribution: that layer was never given a fair test.

Test in progress (framework spike, user decision 2026-11-29):

1. **MAUI re-test** — rebuild the cursor resources with out-of-band
   IDs (217-class) and re-run the §3 protocol in the existing app.
   Pass = crosshair displays as itself, blank as blank.
2. **Pure WinUI 3 spike** — same cursor, same protocol, no MAUI.
3. **WPF + SkiaSharp spike** — same cursor, same protocol; WPF loads
   custom cursors natively from `.cur`.
   All three also measured on mouse-event delivery and keyboard
   handling, so the framework decision rests on the whole picture,
   not the cursor alone.

Until the re-test lands, no conclusion in §4–§5 about *why* the
substitution happens should be treated as settled. What is settled
is the symptom (§3) and the delivery facts (mouse messages, §4).

### Outcome (2026-11-30)

**The hypothesis is confirmed, with one refinement.** The re-test
(ids **217 crosshair / 218 blank**) passed in the existing MAUI
app: the crosshair displayed as itself (hotspot (16,16), 25×25
bbox, the glyph's own 49 line pixels, stable 0–30 s) and the
blank applied as a truly transparent cursor, under the same
GetCursorInfo + DrawIconEx protocol that recorded the §3 symptom.
The refinement: out-of-band ids are necessary but not sufficient
on the WinRT `CreateFromModule` route — **the resource must also
live in the app module itself**. The same ids in the side DLL
throw 0x80070716 (resource name not found) in both MAUI and a
pure WinUI 3 spike, while plain Win32 `LoadCursor` reads that DLL
fine. The working spike route embedded rc-compiled resources
into the exe (post-build injection for MAUI; `Win32Resource` at
build time for the WinUI spike).

So §1's status is: the hosting-layer conclusion of passes 8–9 was
a **misattribution** — the layer was never given a fair test,
because the ids collided and the resource sat where the WinRT
loader does not look. What survives from §4 as a genuine MAUI
deficit is mouse-message delivery (the poll), which the spike
confirmed is framework-specific: both the WinUI 3 and WPF spikes
received SendInput through ordinary pointer events.

A second test the user asked for — a true hide via
`ShowCursor(FALSE)` driven from the poll gate, selecting no glyph
at all — balanced its counter perfectly (FALSE→−1, TRUE→0, 18
transitions) but did **not** hide the displayed cursor: the
standard arrow remained over the canvas by external sampling and
by the app's own in-process sampler. Counter discipline is not
display control in this hosting; the embedded-resource route is
the one that works.

Full evidence: `FM-Framework-Spike-Comparison.md`, captures in
`spike-captures/` (workspace). The spike's dev-tree changes were
restored byte-for-byte; adopting the fix in the app (merged .res
at build time, CursorManager pointed at the exe module) is a
separate, user-gated change.

## 7a. The comparison, measured

Framework spike, 2026-11-29/30. One protocol for every column:
pointer parked over the canvas from the interactive session,
`GetCursorInfo` + `DrawIconEx` captures of the displayed cursor at
0/5/15/30 s, `SendInput`/`keybd_event` for delivery tests. Harness
evidence throughout — the user's physical hand remains the final
check, as it correctly was for passes 6–9.

| Capability | MAUI baseline (ids 101/102, side DLL) | MAUI re-test (ids 217/218, exe-embedded) | MAUI true-hide (`ShowCursor`) | WinUI 3 spike | WPF spike |
|---|---|---|---|---|---|
| Crosshair displayed as itself | FAIL — hourglass | **PASS** — hotspot (16,16), bbox 25×25, 49 line px, stable 0–30 s | n/a (no glyph applied) | **PASS** — exe-embedded variant; the side-DLL variant failed 0x80070716 | **PASS** — capture byte-identical to the MAUI re-test's |
| Blank truly blank | FAIL — I-beam | **PASS** — the blank's own handle, 0 opaque px in the resource | **FAIL as a hide** — counter perfect (−1/0, 18 balanced transitions incl. Alt+Tab) but the arrow stayed displayed, by external sampling *and* the app's own in-process sampler | **PASS** | **PASS** |
| Arrow elsewhere in the window | PASS | (not re-measured) | PASS — arrow everywhere, which is the failure | PASS after real movement; the crosshair persisting after `SetCursorPos` *teleports* only is a harness artefact, recorded as one | PASS |
| Mouse via ordinary events | FAIL — 2 moves in a full session; 16 ms `GetCursorPos` poll instead | unchanged — the poll stays | unchanged | **PASS** — ≈23/25 sweep moves + press via `PointerMoved` | **PASS** — sweep to #25 + presses via `MouseMove` |
| Keyboard via normal handling | PASS | PASS | PASS | PASS — handler needed on the root grid, not the canvas alone | PASS |
| Second top-level window | works | — | — | PASS — arrow over the panel window | PASS per the app log; the probe's UIA pass missed the panel (harness caveat) |

Per-column notes:

- **MAUI re-test** is the fix route adopted by user decision
  (2026-11-30): one merged `.res` (icon + manifest + cursors at
  217/218) embedded in the exe, `CursorManager` pointed at the exe
  module. The spike proved the identical bytes by post-build
  injection; the production build-time form (past MAUI's
  icon/manifest defaults — csc CS1564/CS1565 in the spike's first
  attempt) is the first task of the adoption pass.
- **True-hide** remains a sound idea in a framework whose display
  the `ShowCursor` counter governs; in this hosting it does not.
  Why is inference (island input under a different counter); the
  display fact itself was measured twice over.
- **WinUI 3** is the standing alternative: no measured deficit,
  ordinary mouse delivery, the same exe-embedded cursor recipe;
  engine, settings, `.fmkr` and glyphs carry over, the shell,
  pages and drawers would be rebuilt.
- **WPF** was the only route where the cursor was free (a `.cur`
  file, no resource ids at all) and everything passed first try —
  at the price of the SkiaSharp.Views.WPF NU1701 .NET Framework
  compatibility-shim warning and a frozen framework.

## 8. Evidence on file

- Hourglass diagnostic: `~/workspace/floating-marker-windows/hg-diag/`
  (captures per state, `fm-hg-results.txt`).
- Pass reports and per-pass state: `FM-Windows-Rewrite-Picture.md`
  entries 2g–2j (2h corrects 2g; the cursor parts of 2i/2j are
  subject to §7).
- Cursor generator + verification: `app/Cursors/`.
- Spike comparison: `FM-Framework-Spike-Comparison.md`, captures in
  `spike-captures/{winui,wpf,maui-retest,maui-hide}/`.
