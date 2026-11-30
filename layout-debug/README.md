# Layout debug system — Floating Marker Windows

The standing rule for this project: **a layout claim rests on measured
boxes, never on screenshots or source coordinates alone.** A page can
compile, render, and look plausible while its boxes are wrong —
crushed containers, panels parked outside their frame, labels
spilling out of their keys. This folder holds the tools that measure,
for both surfaces of the project.

## 1. Web UI designs (the artifact design studies)

Designs are built as web artifacts first (their graphic design is
better than stock MAUI controls). To check one:

1. Export the artifact to a single HTML file and serve it locally
   (`python3 -m http.server`).
2. Drive its states and dump every box with `web-layout-probe.mjs`
   (in this folder). A *state* is one configuration of the design:
   a display scenario, a drawer open, a menu option, a panel placed
   interior/exterior. The probe clicks controls and presses the
   design's own keys (J/K/L/M), then records
   `getBoundingClientRect` for the first instance of every
   tag.class in the page.
3. Check relations, not impressions. The relations that have caught
   real faults in this project:
   - a **closed** panel or drawer has *no box* (absent or 0×0) —
     "parked off-screen" boxes that merely get clipped are faults
     waiting for a container change;
   - an **open** panel's edges stay inside its frame (the simulated
     display, the window);
   - an **exterior** drawer's far edge stays inside the display —
     the stage must grow to contain window + exterior drawer;
   - a **hidden-mode** container is `display:none`, not
     width-collapsed (collapsed children still render as slivers,
     and their contents overflow the sliver);
   - a **label** stays inside its control's box at every width the
     design supports (narrow windows are where dual-legend keys
     spill);
   - arriving in a scenario leaves a usable canvas (drawers that
     were floating panels must not all arrive open).
4. Screenshot the same states afterwards for look and feel. The
   screenshot is the second check, never the first.

The probe generalises the ALE layout tooling: the full snapshot
analyzer (overflow offenders, overlaps, wireframe SVG) is ALE's
`layoutSnapshot`, vendored on the dev VM at `~/workspace/layout-tools`
(`snapshot.mjs`, `assess-section.mjs`); use it for whole-page
overflow/overlap findings, and this probe for state-by-state box
relations in interactive designs.

First run (2026-11-30, `floating-marker-ui-design`): 12 states
measured; six faults found and fixed — single-window float stacks
crushed to 24px slivers instead of hidden, a closed Drawing Settings
panel keeping a 223×27 box, the open DS panel landing 146px outside
the laptop display, the exterior keyboard hanging 157px below the
desktop display's bottom edge, keyboard sublabels spilling out of
37px keys in the narrow window, and the laptop scenario arriving
with two drawers open over a 28px canvas band.

## 2. The Windows app (MAUI)

The app's equivalent is the UIA box-assertion harness:
`fm-state-matrix.ps1` (in this folder) launches the app and walks
the whole arrangement state matrix — launch defaults, the three
interior drawers, the edge-square rail + section panel, the
keyboard's interior/exterior placements, and the custom window
chrome — asserting control rectangles and relations through UI
Automation and Win32 window rects. It supersedes the pass-3
`fm-layout-assert.ps1`, which was not preserved. The matrix
refuses to drive input when it cannot hold the foreground (exit
2): on a shared desktop it must never send keys or clicks into
another app's windows. Same discipline, different surface:
relations over measured rects, run per pass, with the numbers
reported alongside any layout claim.

## Rule of thumb

If a sentence says a panel "is at", "fits", "aligns", "doesn't
overlap", or "is hidden", it should be traceable to a measured box
from one of these two tools, in the state the sentence is about.
