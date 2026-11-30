# FMScript — design record

Floating Marker's scripting language: a scripting language made out of
graphical containers. This folder is the project's home: the design as
it stands, the user's source notes, and the preview artifact record.
Status (2026-11-30): a beginning step — a design direction and a
rendered preview, not an implementation. To be returned to and worked
on later.

## The web artifact

- **FMScript Preview**, artifact slug **`fmscript-preview`** (web
  artifact in the Muse catalog, sidebar). It is revisable in place:
  future work edits that artifact (same slug), it does not start a
  new one.
- A static snapshot of the preview as built on 2026-11-30 is
  `fmscript-preview-snapshot.html` in this folder. The snapshot is a
  record only; the live artifact is the revisable one.

## Sources (in `sources/`)

- `fmScript.rtf` — the user's FMScript notes: modes, operations,
  anchors, the unit of repetition code area.
- `gg_scripting_notes.rtf` — the user's GGScript notes: operations
  buttons bound to keys F6–F10, plist-declared functions with typed
  parameters, parameter tables, loops and repeat scaffolding.
- `if-elseif-screenshot.png` — the user's screenshot of a conditional
  rendered as a table of branch columns (from a different discussion;
  its information layout was kept, its code-like form was not).

## What FMScript is

- A script is **stored as XML**; the stored form is compact and
  machine-shaped. The **rendering is different from the plain text
  format**: the renderer expands stored tokens (a scale token renders
  as `SCALE 200%`), and a shape's properties render as multi-column
  tables that do not exist that way in the file.
- **Structure is layout, not punctuation.** No curly braces. A loop
  is a module whose left rail carries the loop's specification. A
  conditional is a table (see LOGIC FLOW below). The indication that
  a construct is in the code is the container itself.
- **Modes** (from the notes):
  - `selectedShape` — the script runs over the `selectedShapes` array
    / `selectedShape` (index 0) variables.
  - `generate` — builds from the set anchor point.
  - `controlApp` — can control the UI and activate any drawing or
    file save/export function through the app's Event message. Used
    by both users and AI agents. (The user, 2026-11-30: "It would let
    you control the app too.")
- **Operations** are verbs acting on the selection, each with an icon
  at its left: STAMP-IN-PLACE, TRANSLATE, TRANSLATE-STAMP,
  SCALE-RELATIVE-TO-OBJECT, MIRROR, MIRROR-STAMP, ROTATEAROUND,
  ROTATIONAROUND-AND-STAMP (e.g. `30DEG 10X 200PX_RADIUS`),
  GLIDE-ROTATE-STAMP, GRID STAMP. Sequential commands for an object
  are placed right after the object name and a colon.
- **Anchors are first-class**: MAKE-ANCHOR-POINT, and use of the
  permanent, selection, or internal (bounds) anchor point.
- **Unit of Repetition Code Area (URCA)**: a code area bound to a
  shape (e.g. a SQUARE with its ROTATEAROUND sequence) that PRODUCES
  an object variable (`URCA-1`), which then has its own command
  sequence (`URCA-1: STAMP-IN-PLACE, ROTATEAROUND …`).
- **Scripts bind to keys**: in the GGScript notes, F6–F10 are
  operations buttons — a key is a script. Functions are declared with
  typed parameters (a plist form: PARAM1 > NUMBER, PARAM2 >
  DIRECTIONSTRING, …); keywords include selectedObject,
  firstSelectedObjectInArray, firstPoint, centerOrigin,
  rectangleBottomLeft, centerRotationInDegrees, count. Parameter
  entry happens in tables that enforce minimum/maximum values and
  cross-parameter constraints. Loop forms include incremental and
  decremental loops with a `loopIndex`, and every-Nth loops (use the
  loopIndex for staggered effects). Repeat scaffolding is a script
  primitive: radialRepeatScaffolding (every N degrees),
  gridRepeatScaffolding (row/column/spacings).

## Design principles established in discussion (2026-11-30)

1. **More graphical, all the way through.** The language's treatment
   applies at every level: containers for structure, graphical
   arguments, graphical conditions. Anything that looks like a text
   programming language is a candidate for redesign.
2. **Naming is not like conventional code.** Commands name what
   happens to the drawing (STAMP-IN-PLACE, TRANSLATE-STAMP,
   UNIT_OF_REPETITION_CODE_AREA), in the vocabulary of the drawing
   machine — not the program's constructs (no if/for/call vocabulary).
   Same principle as Floating Marker itself: no thinking about the
   program's own workings.
3. **Arguments are graphical units.** An argument shows what it is,
   with its name: `30DEG` carries an angle wedge, `10X` a repetition
   indication, `200PX_RADIUS` a radius glyph (centre point to a
   circle's edge) named RADIUS. The value stays readable; the glyph
   and name accompany it.
4. **Conditions are scales, not expressions.** A comparison renders
   as a scale of the property's own kind with the satisfying region
   shown. `angleOfCursorLine > 60 && angleOfCursorLine < 120` is a
   sector of a dial: a 0–180° semicircle with the 60–120 sector
   filled and the edge numbers at its bounds. The conjunction is the
   band; `>`, `<`, `&&` do not appear in the rendered form. (A length
   would get a bar with a span; a count, ticks with a cutoff.)
   Storage may keep the textual condition; only the rendering must
   be graphical.
5. **LOGIC FLOW** (the conditional, renamed and generalised): the
   branch table's layout of information was judged better and is
   kept — branch columns, condition headers over bodies — with
   **arrows on the table's edges** showing how the **logic falls
   through**: in at the first branch, a match turns down into the
   body, a non-match flows along the edge to the next branch, and a
   final NO MATCH exit leaves the table. The module is **not** an
   if-elseif or a switch: it is a user-configurable logic block that
   can do both and other things, because the user can add branches
   and configure the block (e.g. FIRST MATCH / ALL MATCHES match
   mode, ADD BRANCH). "if-elseif" as a name is dropped.
6. **Bodies are FMScript content, not code.** Placeholder text bodies
   from the other discussion (`radius--; doFunc1();`) are replaced by
   the language's own rows: named operations with graphical argument
   units (a RADIUS step), and unit references for function calls
   (UNIT-1 … in the URCA style) — no parentheses, no semicolons.
7. **No self-pitching copy** in any preview or UI: the document
   presents itself; labels are the document's own.

## The goal: shape tools built out of FMScript

The user's goal (discussed 2026-11-30): **the various shape tools
are built out of FMScript someday.** A wide range of features is to
go into FMScript, all consistent with the goal of making it more
graphical.

Assessment recorded in the discussion (Kavi's, endorsed as the
working picture):

- A tool becomes a document in the same language as everything else:
  a key in a layout bound to a script that runs over the app's Event
  layer. Tools become visible, forkable, and repairable by the user
  (a parallelogram variant of the rectangle tool is a copied script
  with one rule changed, not a feature request). Keys emit events,
  scripts compose events, tools are scripts, and controlApp mode
  lets an AI agent author tools in the same medium.
- **The steering loop cannot be scripted.** A shape tool lives at
  pointer rate; steering and preview rendering stay native. The
  split: scripts own the tool's logic (what a deposit means, how
  points accumulate, what End produces); the native layer owns
  steering, the live preview, and the tip sweep. Scripts run at key
  and deposit events, which are human-rate.
- **Scripts need state and steps.** A shape tool is a conversation
  across several deposits: current step, collected points, preview
  contents. FMScript needs a mid-sequence script notion; the URCA
  and the scaffolding primitives gesture toward it.
- **First proof candidate: the quad tool** (Shape in Quad). Its
  semantics are completely known — NCTQuad's homography, verified
  in the Windows port to 2.8e-14 — so re-expressing it as a script
  tests a future runtime against an exactly checkable result.
- Background fact: on the Mac, of the three shape entities only the
  quad construction was finished; the rectangle and ellipse deposit
  paths were never completed. In the Windows port the three are C#
  (`Engine/Shapes.cs`): rectangle = parallelogram completion,
  ellipse = NibGlider's centre + radius-distances rule, quad = the
  NCTQuad port.

## How the preview was built (2026-11-30)

One script document, "Cursor Fan": mode chips (selectedShape,
controlApp) and the selection-anchor chip; the LOGIC FLOW table
(four angleOfCursorLine branches as dial-sector conditions over
graphical bodies, edge flow arrows, configuration strip); a loop
module (left rail `2X, INDEX 0, END 10:`) holding a Unit of
Repetition Code Area producing URCA-1 and URCA-1's command sequence;
an operations sequence with graphical argument units; a result panel
drawing what the script produces (12 squares stamped at 30° steps
around the anchor, stepping inward); and a Rendered / Stored (XML)
toggle showing the same script in its compact stored form.

Revision history of the preview, in order: initial build from the
notes + screenshot → if-elseif redesigned as a sidebar module, then
**reverted to the table** at the user's direction (better layout of
information) with edge arrows added → graphical argument units →
dial-sector conditions → renamed LOGIC FLOW with configuration
strip and graphical bodies.

## Open questions (recorded, not decided)

- How much free expression lives inside a cell/body before it wants
  to be text again.
- How deep containers nest before the layout gets heavy.
- How a running script is watched: stepping, highlighting the active
  branch/column — the drawing machine should show its work spatially.
- The mid-sequence script state model (see shape tools above).
- Where FMScript's runtime eventually lives in the Windows port
  (over the existing single key-click event funnel —
  `HandleKeyClick` — is the natural seam).
