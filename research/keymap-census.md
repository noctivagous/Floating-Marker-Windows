# FM Keymap Census — Floating Marker (Mac) vs the Windows port

Pass 12 deliverable (2026-11-30). Method: FM's
`keyboardMappingsDescriptions.plist` parsed completely — all
132 entries. Each entry's `functionString` was cross-checked
against FM's Swift sources (`InputInteractionManager`,
`LineWorkInteractionEntity`, `PaperLayer`, settings managers):
an entry is **FM-dead** when the plist marks it
`isTempDisabled`, when no implementation of the function
exists anywhere in FM, or when the entity body is an empty
stub. Port status is from the port's dispatch code plus the
pass-12 harness (saved-file diffs and status-readout evidence;
see the picture doc, entry 2p).

Keys are expressed as **physical keys of the general layout**
(modifier + key), since future selectable layouts will remap
them. FM's plist keys are Mac keycodes with modifier prefixes
($ = Shift, ^ = Ctrl, ~ = Option, @ = Cmd); the key column
below is the physical key each keycode names. The port stands
Ctrl in for Cmd, as elsewhere.

**Totals (132 plist entries): Implemented 63 · Deviating 12 ·
Missing 43 · FM-dead/stub 14.** Plus one literal-key entry
('C') and the code-only bindings after the tables.

Status key: **I** implemented · **I¹²** implemented/fixed in
pass 12 · **D** deviating (works differently, note says how) ·
**M** missing (one-line note + rough size) · **FM-dead** not a
port gap.

## Plain keys

| Key | FM function | FM | Port |
|---|---|---|---|
| A | End — deposit/finalize the live sequence | live | **I** — End in both families; FM semantics (DrawingEntity.end: deposit from final state, escape before it) |
| S | Move Line into Shape — while drawing, move the live point to the stroke's first point | live | **D** — port S deposits a smoothed point, per FM's own Keyboard Panel caption ("Smoothed Points") and the user's sequence model; FM is internally inconsistent (plist vs XIB). Port follows the caption/model |
| D | Rounded Corner | live | **I** |
| F | B-Spline | live | **I** |
| H | Dab — one brush-tip dab at the cursor | live | **D** — port H steers the cursor left (keyboard-steering convention; FM has no keyboard steering, its mouse steers). The dab function itself is **missing** (small: a one-point tip stamp; the W stamp machinery is adjacent) |
| G | Hard Corner | live | **I** |
| Z | Arc By Three Points | live | **I** with a deliberate key divergence: the port binds the arc to the **digit 6** (user direction, 2026-11-30); FM binds it to physical Z. Port Z = undo-or-erase |
| X | Move Selection Anchor Point | live | **I** with note — with a selection, X sets the anchor (FM); with no selection the port's X is Redo (FM: inert). Documented pass 6 |
| C | Rounded Corner Bowed Line, facing B | live | **I** while drawing; at idle C begins Rectangle Select (see the literal 'C' entry) — the port resolves FM's double claim by state |
| V | Vanishing Point | **FM-stub** — entity body is empty | — not a gap |
| B | Hard Corner Bowed Line, facing B | live | **I** |
| Q | Erase Last Live Point | live | **D** — port Q cancels the whole sequence in both families, per the user's stated model (End finalizes, Q cancels). Erasing the last live point exists on Backspace and on Z-while-drawing |
| W | Stamp | live | **D** — FM stamps the current segment (and selected objects); the port stamps the whole live stroke, then continues from its last point (documented pass 4) |
| E | Rounded Corner Bowed Line, facing A | live | **I** |
| R | Complete Line into Shape | live | **I** |
| Y | Ellipse By Two Axes | live | **I** |
| T | Hard Corner Bowed Line, facing A | live | **I** |
| = | "Width Palette Index Increment" — the plist name lies: the code nudges `bezierPathStrokeWidth` by **+0.5** | live | **I¹²** — `MarkerSettings.NudgeBrushWidth(+0.5)`; file proof: deposited points carry `brushSize` 11.5 |
| − | Width decrement (−0.5, same naming trap) | live | **I¹²** |
| ] | Stroke Scale Increment | live | **I** — selection scale / tip resize (pass 6 tiers) |
| O | Rectangle Brush Tip | live | **I¹²** — sets tip CHISEL |
| U | Rectangle By Two Lines | live | **I** |
| [ | Stroke Scale Decrement | live | **I** |
| I | Ellipse Brush Tip | live | **I¹²** — sets tip OVAL (plain I inside point editing remains Insert: the modal branch pre-empts, as FM's modes pre-empt) |
| P | Uniform Brush Tip | live | **I¹²** — sets tip UNIFORM |
| L | Toggle Layers Panel | live | **I** — Layers drawer |
| J | Shape in Quad | live | **I** |
| ' | Azimuth Clockwise | live | **I** — tiers measured from FM's code in pass 6 (the plist's "15°" text disagrees with the code's step; the port follows the code) |
| K | Toggle Paint Tray | live | **I** — Ink Tray drawer |
| ; | Azimuth Counterclockwise | live | **I** |
| , | Subtraction (combinatorics on selection / live mode) | live | **M** — post-parity tranche (combinatorics, user decision 2026-11-29) |
| / | Union | live | **M** — tranche |
| N | Nozzle Subtract | **FM-dead** — no implementation exists | — not a gap (the Nozzle *family* remains a named future family in the user's model) |
| M | Nozzle Add | **FM-dead** — no implementation exists | — not a gap |
| . | Intersection | live | **M** — tranche |
| Tab | Select | live | **I** |
| Space | Cart | live | **I** |
| Backspace | Delete Selected Objects | live | **I** — port also erases live points while drawing (dual claim, documented) |
| Esc | Escape Current Activity | live | **I** — whole-sequence escape, FM semantics (pass 12) |
| Keypad + | Azimuth Clockwise | live | **M** — small: keypad +/− are not translated by the port's key map; the function itself is on ' and ; |
| Keypad − | Azimuth Counterclockwise | live | **M** — small, same note |
| Keypad 1 | Brush Angle 225° | live | **I¹²** — keypad compass |
| Keypad 2 | Brush Angle 270° | live | **I¹²** |
| Keypad 3 | Brush Angle 315° | live | **I¹²** |
| Keypad 4 | Brush Angle 180° | live | **I¹²** |
| Keypad 6 | Brush Angle 0° | live | **I¹²** |
| Keypad 7 | Brush Angle 135° | live | **I¹²** |
| Keypad 8 | Brush Angle 90° | live | **I¹²** |
| Keypad 9 | Brush Angle 45° | live | **I¹²** |
| Left | Brush Width Down | live | **D** — port arrows steer the cursor (keyboard-steering convention); FM's arrows resize the tip because its mouse steers. Width lives on =/−, the palette digits and the panel |
| Right | Brush Width Up | live | **D** — same |
| Down | Brush Height Down | live | **D** — same; tip height is set in Marker Settings |
| Up | Brush Height Up | live | **D** — same |
| C (literal 'C' entry) | Rectangle Select | live | **I** — state-resolved with the C bow key (idle = rectangle select, drawing = bow) |

## Shift keys

| Key | FM function | FM | Port |
|---|---|---|---|
| Shift+D | Switch Rounded Corner — cycle arc → b-spline → bevel | live | **I¹²** — census fix; cycles `DrawingSettings.CornerRoundingType`, which the D deposit honours |
| Shift+G | Group Selected Objects | **FM-dead** — `isTempDisabled` | — |
| Shift+X | Move Object Anchor Point | **FM-dead** — no implementation exists | — |
| Shift+] | Stroke Scale Increment, upper tier | live | **I** (pass 6 tiers) |
| Shift+[ | Stroke Scale Decrement, upper tier | live | **I** |
| Shift+P | Uniform Path Brush Tip | live | **I¹²** |
| Shift+' | Azimuth Clockwise, upper tier (45°) | live | **I** |
| Shift+; | Azimuth Counterclockwise, upper tier | live | **I** |
| Shift+\ | Pull Selected To Palette | live | **D** — Pull exists as a Marker Settings panel button (pass 3); the key is not bound, and full apply-to-selection behaviour was not verified in this pass |
| Shift+Down | Step Down Corner Rounding Length (FM rule: <5 → 5, else −10) | live | **M** — small, but the keys conflict with the port's Shift+arrow fine steering; `CornerLength` is settable in Drawing Settings |
| Shift+Up | Step Up Corner Rounding Length | live | **M** — same |
| Ctrl+Shift+Down | Layer Step Away From Base Layer | live | **M** — medium: layer reordering is not in the port |
| Ctrl+Shift+Up | Layer Step Toward Base Layer | live | **M** — medium, same |

## Ctrl keys (FM's ^ layer)

| Key | FM function | FM | Port |
|---|---|---|---|
| Ctrl+A | Toggle Angle Snapping | live | **I¹²** — census fix (toggles `DrawingSettings.SnapAngle`) |
| Ctrl+D | Instant Export Canvas | **FM-dead** — no implementation exists | — |
| Ctrl+H | Shading Shapes Mode Toggle | live | **D** — the port's Ctrl+H toggles the shading state chip; FM's shading-shapes drawing mode itself is not ported (its Drawing Settings section is state only). Large |
| Ctrl+G | Toggle Grid Snapping | live | **I¹²** — census fix |
| Ctrl+X | Move Permanent Anchor Point | live | **M** — medium: the permanent-anchor/replication system is not ported (settings state exists) |
| Ctrl+C | Adjust Export Frame Center | **FM-dead** — `isTempDisabled` | — |
| Ctrl+V | Toggle Vanishing Point Lines | live | **M** — large: the perspective/vanishing-point system is not ported (settings state exists) |
| Ctrl+R | Replicate Selected | live | **M** — large: replication is not ported |
| Ctrl+O | Toggle Path Snapping | live | **D** — conflict: the port's Ctrl+O is Open (Windows convention). The `SnapPaths` toggle exists in Drawing Settings; the key is unbound |
| Ctrl+P | Toggle Point Snapping | live | **I¹²** — census fix |
| Ctrl+L | Toggle Length Snapping | live | **I¹²** — census fix (plain L stays the Layers drawer, as in FM) |
| Ctrl+K | Toggle Alignment Snapping | live | **D** — conflict: the port's Ctrl+K is the Keyboard Panel, following FM's own Cmd+K transposition. `SnapAlignment` exists in the panel; the key is unbound |
| Ctrl+\ | Push Palette To Selected | live | **M** — small as a key (Push exists as a panel button, pass 3; see Shift+\ note on behaviour verification) |
| Ctrl+, | Live Combinatorics = Subtraction | live | **M** — tranche |
| Ctrl+/ | Live Combinatorics = Union | live | **M** — tranche |
| Ctrl+. | Live Combinatorics = Intersection | live | **M** — tranche |

## Option keys (FM's ~ layer; the port's Alt)

| Key | FM function | FM | Port |
|---|---|---|---|
| Option+D | Instant Export Selected | **FM-dead** — no implementation exists | — |
| Option+G | Toggle Grid Visibility | live | **I¹²** — census fix (Alt+G toggles `ShowGrid`) |
| Option+Z | Compass (drafting-compass arcs) | **FM-dead** — `CompassKeyPress` exists nowhere in FM | — |
| Option+V | Toggle V.P. Lines Snapping | live | **M** — large: perspective system |
| Option+E | Adjust Export Frame Corner | **FM-dead** — `isTempDisabled` | — |
| Option+= | Stroke Width Increment | live | **I¹²** — Alt tier allowed on the nudge branch |
| Option+− | Stroke Width Decrement | live | **I¹²** |
| Option+] | Stroke Scale Increment, lower tier | live | **I** (Alt tier, pass 6) |
| Option+[ | Stroke Scale Decrement, lower tier | live | **I** |
| Option+P | Uniform Path for Thin Line Work — uniform path + stroke only + 1 pt | live | **I¹²** — all three effects applied (status proof: last set = BrushWidth 1 pt after the tip change) |
| Option+' | Azimuth Clockwise, lower tier (5°) | live | **I** (Alt tier, pass 6) |
| Option+; | Azimuth Counterclockwise, lower tier | live | **I** — FM's plist description for this entry is garbled ("clockwise by 45"); the code governs |
| Option+N | Noising Of Lines Toggle | live | **M** — medium: the noise engine is not ported (`NoisingOn` state exists). Deliberately not bound to a dead toggle in this pass |
| Option+Backspace | Delete Last Stroke | live | **M** — small: no key-driven stroke removal; Undo covers recovery |
| Shift+Option+K | Clear Vanishing Point Lines | live | **M** — large: perspective system |

## Cmd keys (FM's @ layer; the port's Ctrl)

| Key | FM function | FM | Port |
|---|---|---|---|
| Cmd+D | Only Stroke (representation mode) | live | **M** — small-medium: representation modes are settable in Marker Settings; the keys are unbound, and Ctrl+D is the port's Duplicate Selected (conflict for this one) |
| Cmd+F | Only Fill | live | **M** — same family |
| Cmd+G | Fill Stroke | live | **M** — same |
| Cmd+B | Fill Stroke Split (custom representation) | live | **M** — same |
| Cmd+Z | Undo | live | **I** — Ctrl+Z |
| Cmd+X | Redo | live | **I** — Ctrl+Y / Ctrl+Shift+Z / idle X |
| Cmd+E | Jump to Settings Section | live | **M** — small: the jump exists as the Drawing Settings Picker bar; no key bound |
| Cmd+E (entry "@14-3") | Export Frame Toggle | **FM-dead** — `isTempDisabled` | — |
| Cmd+R | Replication Mode Toggle | live | **M** — large: replication |
| Cmd+1 | Layer 1 | live | **I¹²** — census fix (Ctrl+1) |
| Cmd+2 | Layer 2 | live | **I¹²** |
| Cmd+3 | Layer 3 | live | **I¹²** |
| Cmd+4 | Layer 4 | live | **I¹²** — no-op when the document has fewer layers (the default document has 3) |
| Cmd+U | Separate Subpaths | live | **M** — medium: subpath surgery on the selection |
| Cmd+L | Toggle Live Combinatorics | live | **M** — tranche |
| Cmd+J | Join Paths | live | **M** — medium: join selected paths in selection order |
| Cmd+' | Flip Vertically | live | **M** — small-medium: mirror about the anchor; the transform plumbing (rotate/scale) exists |
| Cmd+K | Toggle Keyboard Panel | live | **I** — Ctrl+K |
| Cmd+; | Flip Horizontally | live | **M** — small-medium, same |
| Cmd+\ | Loaded Object — load selection into the loaded-object slot | live | **M** — large-ish: the loaded-object slot is not ported (settings state exists) |
| Cmd+Esc | Cancel Current Activity (`escapeKeyPress`) | **FM-dead** — no implementation exists; plain Esc covers the function in FM and the port | — |
| Cmd+Backspace | Delete All Strokes (current layer) | live | **M** — small-medium, destructive: clear-layer |
| Cmd+Left | Brush Angle 180° | live | **M** — small: the key is unbound (Ctrl+arrows steer in the port); the function is on Keypad 4 |
| Cmd+Right | Brush Angle 0° | live | **M** — small: same; function on Keypad 6 |
| Cmd+Down | Move Selected Down (z-order) | live | **M** — small-medium: stroke order within a layer exists in the model |
| Cmd+Up | Move Selected Up | live | **M** — same |
| Cmd+Shift+Down | Move Selected to Back | live | **M** — same family |
| Cmd+Shift+Up | Move Selected to Front | live | **M** — same |

## Ctrl+Option and other combined layers

| Key | FM function | FM | Port |
|---|---|---|---|
| Ctrl+Option+D | Instant Export Frame | **FM-dead** — `isTempDisabled` and no implementation | — |
| Ctrl+Option+Left | Decrease Basic Hues Saturation | live | **M** — the alternate-palette colour system; Ink Tray tranche territory |
| Ctrl+Option+Right | Increase Basic Hues Saturation | live | **M** — same |
| Ctrl+Option+Down | Decrease Basic Hues Brightness | live | **M** — same |
| Ctrl+Option+Up | Increase Basic Hues Brightness | live | **M** — same |
| Ctrl+Shift+G | Ungroup Selected | **FM-dead** — `isTempDisabled` | — |

## Code-only bindings (not in the plist)

| Binding | FM source | Port |
|---|---|---|
| Digit row `,1–9,0 → palette segments 0–10 | `InputInteractionManager.keyDown`: `numKeysAndTildeDict` checked **before** plist dispatch, in any drawing state, and returns | **I** — same dispatch position (after the modal branches, before the keymap dispatch), same any-state reach (pass 12; harness: segment changes mid-path change later points' `brushSize` 11→19; mid-shape leaves the sequence alive). **Digit 6 deliberately diverges**: FM's dict maps keycode 22 (digit 6) to segment 6, and the arc to physical Z; the port binds 6 to the arc (user direction). Segment 6 remains selectable by clicking the strip |
| Keypad digits → alternate-palette colours | `InputInteractionManager.swift:210-227` — the whole block is **commented out in FM** | FM-dead — the port's keypad digits are the brush-angle compass instead (the plist's live binding) |
| Dispatch order: rectangle-select check → digits → plist functions | `InputInteractionManager.keyDown` | **I** — the port's modal branches → palette branch → KeyMap dispatch mirrors it |
| Shifted drawing keys | FM: a shifted letter is a separate plist entry; unlisted shifted letters are inert | **I¹²** — census fix: the drawing dispatch is gated on !Shift; the one shifted entry in its territory (Shift+D) is handled by its own branch |

## What the census says, plainly

- The drawing-machine core — point deposits, the arc, the
  shape entities, End/Q/Esc, selection/cart, azimuth and
  scale tiers, the palette — is fully implemented, most of it
  verified by saved-file diffs in this pass and passes 4–6.
- Everything missing falls into named buckets the user has
  already sequenced: combinatorics + live combinatorics
  (post-parity tranche), the perspective/vanishing-point
  system, replication + permanent anchor + loaded object,
  and the Ink Tray's colour-system keys. None of it is
  drawing-core.
- The remaining missing items are small, independent, and
  listed with sizes above for prioritisation: flips,
  z-order moves, join paths, separate subpaths, delete last
  stroke / delete all strokes, representation-mode keys,
  the Cmd+E jump key, keypad +/−, corner-length step keys,
  layer stepping, Push/Pull keys.
- 14 of FM's 132 entries are dead in FM itself — the port
  owes nothing for them, including FM's own unimplemented
  Nozzle add/subtract keys (the Nozzle *family* is still a
  named future family; FM gives it no working keys to port).
