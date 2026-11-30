// Renders reference arc images with the official drawing routine.
//
// The routine is sliced verbatim out of the shipped renderer bundle
// (`arc_draw.raw.js`, produced by `slice_draw.mjs`). Only the two free
// identifiers it closes over are supplied here:
//
//   zg  -> Number                     (the bundle's `new zg(x)` is `new Number(x)`)
//   Hg  -> tinycolor                  (`.mix(...).toHexString()`)
//
// Chromium's canvas2d is the same Skia rasteriser the app's renderer uses, so
// the produced pixels are the reference the C# renderer must match.
//
// Usage:
//   node render_ref.mjs [--out ../../../_local/refrender] [--port 9333]
//
// Writes one PNG per case plus `index.json` describing each case.

import { readFileSync, writeFileSync, mkdirSync, mkdtempSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join, resolve } from 'node:path';
import { tmpdir } from 'node:os';
import { spawn } from 'node:child_process';
import http from 'node:http';

const here = dirname(fileURLToPath(import.meta.url));
const argv = process.argv.slice(2);
const arg = (name, fallback) => {
  const i = argv.indexOf('--' + name);
  return i >= 0 ? argv[i + 1] : fallback;
};

const outDir = resolve(here, arg('out', '../../_local/refrender'));
const port = Number(arg('port', '9333'));
const chrome = arg('chrome', 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe');

// Widget geometry is expressed for the 960x231 OSD canvas; the app renders the
// OSD at 1920x462, so the numbers handed to the routine are doubled.
const SCALE = 2;
const base = { radius: 60, width: 20 };

const cases = [];
const push = (name, props) => cases.push({
  name,
  props: {
    radius: base.radius * SCALE,
    width: base.width * SCALE,
    startColor: 'rgba(25, 0, 255, 1)',
    endColor: 'rgba(0, 136, 255, 1)',
    bgColor: 'rgba(0, 111, 255, 0.18)',
    cornerRadius: false,
    minValue: 0,
    maxValue: 100,
    ...props,
  },
});

// full ring: straddles the 50 percent two-hemisphere switch-over
for (const v of [0, 5, 15, 30, 45, 49, 50, 51, 60, 75, 90, 100]) {
  push(`ring360_v${v}`, { angleStart: 0, angleEnd: 360, value: v });
}
// three-quarter ring, sweep 270 > 180 -> big-arc branch
for (const v of [20, 40, 60, 85]) {
  push(`ring270_v${v}`, { angleStart: 0, angleEnd: 270, value: v });
}
// exactly half a turn: sweep == 180 is NOT > 180 -> small-arc branch
for (const v of [25, 60]) {
  push(`ring180_v${v}`, { angleStart: 0, angleEnd: 180, value: v });
}
// narrow arc -> small-arc branch
for (const v of [40, 90]) {
  push(`arc030_150_v${v}`, { angleStart: 30, angleEnd: 150, value: v });
}
// round caps and a red-to-white ramp
push('ring360_roundcaps_v70', { angleStart: 0, angleEnd: 360, value: 70, cornerRadius: true });
push('ring360_rw_v35', {
  angleStart: 0, angleEnd: 360, value: 35,
  startColor: 'rgb(206, 19, 19)', endColor: 'rgb(255, 255, 255)',
  bgColor: '#cccccc',
});

function pageScript(drawSrc, caseList) {
  return `(() => {
  const zg = Number;
  function parseCss(css) {
    if (css[0] === '#') {
      const h = css.slice(1);
      const v = h.length === 3
        ? h.split('').map((c) => parseInt(c + c, 16))
        : [parseInt(h.slice(0,2),16), parseInt(h.slice(2,4),16), parseInt(h.slice(4,6),16)];
      return { r: v[0], g: v[1], b: v[2], a: 1 };
    }
    const p = css.slice(css.indexOf('(') + 1, css.lastIndexOf(')')).split(',').map(parseFloat);
    return { r: p[0], g: p[1], b: p[2], a: p.length > 3 ? p[3] : 1 };
  }
  const Hg = { mix(c1, c2, amount) {
    const a = parseCss(c1), b = parseCss(c2);
    const p = (amount === 0 ? 0 : (amount || 50)) / 100;
    const o = { r: (b.r-a.r)*p+a.r, g: (b.g-a.g)*p+a.g, b: (b.b-a.b)*p+a.b, a: (b.a-a.a)*p+a.a };
    const hex = (v) => ('0' + Math.round(v).toString(16)).slice(-2);
    return { toHexString: () => '#' + hex(o.r) + hex(o.g) + hex(o.b) };
  } };
  const out = [];
  for (const c of ${JSON.stringify(caseList)}) {
    const canvas = document.createElement('canvas');
    const n = { value: canvas };
    const e = c.props;
    const s = { value: null };          // the routine's preview <img> ref
    const official = ${drawSrc};
    official();
    out.push({ name: c.name, w: canvas.width, h: canvas.height, url: canvas.toDataURL('image/png') });
  }
  return out;
})()`;
}

function get(path) {
  return new Promise((res, rej) => {
    http.get(`http://127.0.0.1:${port}${path}`, (r) => {
      let b = '';
      r.setEncoding('utf8');
      r.on('data', (c) => { b += c; });
      r.on('end', () => { try { res(JSON.parse(b)); } catch (e) { rej(e); } });
    }).on('error', rej);
  });
}

async function waitForChrome(deadline) {
  while (Date.now() < deadline) {
    try { return await get('/json/version'); } catch { await new Promise((r) => setTimeout(r, 200)); }
  }
  throw new Error('chrome did not expose the debugging port');
}

class Cdp {
  constructor(url) { this.url = url; this.id = 0; this.pending = new Map(); }
  open() {
    return new Promise((res, rej) => {
      this.ws = new WebSocket(this.url);
      this.ws.addEventListener('open', () => res());
      this.ws.addEventListener('error', () => rej(new Error('ws error')));
      this.ws.addEventListener('message', (ev) => {
        const m = JSON.parse(ev.data);
        const p = this.pending.get(m.id);
        if (!p) return;
        this.pending.delete(m.id);
        m.error ? p.rej(new Error(JSON.stringify(m.error))) : p.res(m.result);
      });
    });
  }
  send(method, params = {}) {
    const id = ++this.id;
    return new Promise((res, rej) => {
      this.pending.set(id, { res, rej });
      this.ws.send(JSON.stringify({ id, method, params }));
    });
  }
  close() { try { this.ws.close(); } catch {} }
}

const profile = mkdtempSync(join(tmpdir(), 'refrender-'));
const child = spawn(chrome, [
  '--headless=new', `--remote-debugging-port=${port}`, `--user-data-dir=${profile}`,
  '--no-first-run', '--no-default-browser-check', '--disable-extensions',
  '--hide-scrollbars', '--mute-audio', 'about:blank',
], { stdio: 'ignore' });

let cdp;
try {
  await waitForChrome(Date.now() + 20000);
  const targets = await get('/json/list');
  const page = targets.find((t) => t.type === 'page');
  if (!page) throw new Error('no page target');
  cdp = new Cdp(page.webSocketDebuggerUrl);
  await cdp.open();
  await cdp.send('Runtime.enable');
  const drawSrc = readFileSync(join(here, 'arc_draw.raw.js'), 'utf8').trim();
  const res = await cdp.send('Runtime.evaluate', {
    expression: pageScript(drawSrc, cases),
    returnByValue: true,
    awaitPromise: false,
  });
  if (res.exceptionDetails) throw new Error(JSON.stringify(res.exceptionDetails, null, 2));

  mkdirSync(outDir, { recursive: true });
  const index = [];
  for (const c of res.result.value) {
    const b64 = c.url.slice(c.url.indexOf(',') + 1);
    writeFileSync(join(outDir, c.name + '.png'), Buffer.from(b64, 'base64'));
    index.push({ name: c.name, width: c.w, height: c.h });
  }
  writeFileSync(join(outDir, 'index.json'), JSON.stringify({ scale: SCALE, cases: index }, null, 2));
  console.log(`rendered ${index.length} reference images into ${outDir}`);
} finally {
  cdp?.close();
  child.kill();
}
