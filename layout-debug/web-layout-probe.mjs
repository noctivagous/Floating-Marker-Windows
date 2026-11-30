// web-layout-probe.mjs — measure a web UI design artifact's boxes across its states.
//
// Why this exists: layout claims rest on measured boxes (getBoundingClientRect
// in a real browser), never on screenshots or source coordinates alone — the
// standing rule for Floating Marker work, web designs and the app alike.
//
// Usage:
//   node web-layout-probe.mjs --url http://localhost:8931/page.html \
//       --states states.json --out ./probe-out [--width 1600] [--height 1100]
//
// states.json: an array of steps, each either
//   { "label": "01-default" }                                  (just measure)
//   { "label": "02-laptop", "clickText": "14″ Laptop" }        (click, then measure)
//   { "label": "09-ink",    "key": "j" }                       (press key, then measure)
// For every state it writes <label>.json: one box per (tag.class) first
// instance — x, y, w, h, right, bottom, and the first 40 chars of text.
// Relations to check live in the caller's analysis, e.g.:
//   - a closed panel/drawer has NO box (absent, or 0x0)
//   - an open panel's right edge <= its container's right edge
//   - an exterior drawer's bottom <= the display frame's bottom
//   - a label's box stays inside its control's box
//   - hidden-mode containers are display:none, not width-collapsed
//
// Needs playwright-core + a Chromium headless shell (the ALE layout-tools
// install on the dev VM provides both; EXE path below matches it).
import { chromium } from 'playwright-core';
import fs from 'node:fs';
import path from 'node:path';

const args = process.argv.slice(2);
const opt = (n, d) => { const i = args.indexOf(`--${n}`); return i >= 0 ? args[i + 1] : d; };
const url = opt('url', null);
const statesFile = opt('states', null);
const outDir = opt('out', './probe-out');
const width = Number(opt('width', '1600'));
const height = Number(opt('height', '1100'));
const EXE = opt('exe', `${process.env.HOME}/.cache/ms-playwright/chromium_headless_shell-1248/chrome-headless-shell-linux64/chrome-headless-shell`);
if (!url || !statesFile) { console.error('need --url and --states'); process.exit(2); }
const states = JSON.parse(fs.readFileSync(statesFile, 'utf8'));
fs.mkdirSync(outDir, { recursive: true });

const browser = await chromium.launch({ executablePath: EXE, args: ['--no-sandbox'] });
const page = await browser.newPage({ viewport: { width, height } });
await page.goto(url, { waitUntil: 'networkidle' });
await page.waitForTimeout(1000);

async function dump(label) {
  const data = await page.evaluate(() => {
    const out = {}; const seen = new Set();
    document.querySelectorAll('[class]').forEach((el) => {
      const cls = (el.className && el.className.baseVal !== undefined) ? el.className.baseVal : el.className;
      if (!cls || typeof cls !== 'string') return;
      const r = el.getBoundingClientRect();
      if (r.width === 0 && r.height === 0) return;
      const cs = getComputedStyle(el);
      if (cs.display === 'none' || cs.visibility === 'hidden') return;
      const key = el.tagName.toLowerCase() + '.' + cls.trim().split(/\s+/).join('.');
      if (seen.has(key)) return;
      seen.add(key);
      out[key] = { x: Math.round(r.x), y: Math.round(r.y), w: Math.round(r.width), h: Math.round(r.height),
                   right: Math.round(r.right), bottom: Math.round(r.bottom),
                   text: (el.textContent || '').trim().slice(0, 40) };
    });
    return out;
  });
  fs.writeFileSync(path.join(outDir, `${label}.json`), JSON.stringify(data, null, 1));
  console.log('state', label, Object.keys(data).length, 'boxes');
}
for (const st of states) {
  if (st.clickText) { await page.getByText(st.clickText, { exact: false }).first().click(); await page.waitForTimeout(700); }
  if (st.key) { await page.keyboard.press(st.key); await page.waitForTimeout(700); }
  await dump(st.label);
}
await browser.close();
console.log('done');
