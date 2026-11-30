// Identify which installed font Chromium substitutes for an unknown family.
//
// The official OSD is drawn in Chromium, so a theme naming a font this machine
// does not have still renders -- with Chromium's fallback. This probe measures
// that fallback and prints the same metrics for a list of candidate families, so
// the C# renderer can pick the same one instead of GDI+'s own substitution.
//
// Usage:
//   node font_probe.mjs [--port 9334] [--text "02:14:19"] [--size 120]

import { spawn } from 'node:child_process';
import { mkdtempSync, writeFileSync, mkdirSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import http from 'node:http';

const here = dirname(fileURLToPath(import.meta.url));
const argv = process.argv.slice(2);
const arg = (n, d) => { const i = argv.indexOf('--' + n); return i >= 0 ? argv[i + 1] : d; };
const port = Number(arg('port', '9334'));
const text = arg('text', '02:14:19');
const size = Number(arg('size', '120'));
const chrome = arg('chrome', 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe');

const THEME_FAMILIES = [
  '字魂152号-机甲超级黑',
  '阿里巴巴普惠体',
  '阿里巴巴普惠体 Mediumr',
  'Alibaba-PuHuiTi-Medium',
  'DS-Digital',
];
const GENERIC = ['sans-serif', 'serif', 'monospace', 'system-ui'];
const CANDIDATES = [
  'Arial', 'Segoe UI', 'Microsoft YaHei', 'Microsoft Sans Serif',
  'Tahoma', 'Verdana', 'Calibri', 'SimSun', 'Segoe UI Black', 'Arial Black',
];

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

class Cdp {
  constructor(u) { this.u = u; this.id = 0; this.pending = new Map(); }
  open() {
    return new Promise((res, rej) => {
      this.ws = new WebSocket(this.u);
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

// Quotes only real family names: `"monospace"` would be a named family that
// does not exist, which silently falls through to the default font.
const page = `(() => {
  const generic = ${JSON.stringify(GENERIC)};
  const names = ${JSON.stringify([...THEME_FAMILIES, ...CANDIDATES])};
  const c = document.createElement('canvas');
  const ctx = c.getContext('2d');
  function css(kind, name) {
    return '${size}px ' + (kind === 'generic' ? name : '"' + name + '"');
  }
  function measure(kind, name) {
    ctx.font = css(kind, name);
    const m = ctx.measureText(${JSON.stringify(text)});
    const w = Math.ceil(m.width) + 40, h = ${size} * 2;
    const c2 = document.createElement('canvas');
    c2.width = w; c2.height = h;
    const x = c2.getContext('2d');
    x.font = css(kind, name);
    x.fillStyle = '#fff';
    x.textBaseline = 'top';
    x.fillText(${JSON.stringify(text)}, 20, 20);
    const d = x.getImageData(0, 0, w, h).data;
    let acc = 0, minX = w, maxX = -1, minY = h, maxY = -1;
    for (let i = 3; i < d.length; i += 4) acc = (acc * 31 + d[i]) >>> 0;
    for (let yy = 0; yy < h; yy++) for (let xx = 0; xx < w; xx++) {
      if (d[(yy * w + xx) * 4 + 3] > 128) {
        if (xx < minX) minX = xx; if (xx > maxX) maxX = xx;
        if (yy < minY) minY = yy; if (yy > maxY) maxY = yy;
      }
    }
    return {
      width: Math.round(m.width * 100) / 100,
      asc: m.actualBoundingBoxAscent,
      hash: acc,
      inkW: maxX >= 0 ? maxX - minX + 1 : 0,
      inkH: maxY >= 0 ? maxY - minY + 1 : 0,
      minX: minX, minY: minY,
    };
  }
  const out = {};
  for (const g of generic) out[g] = measure('generic', g);
  for (const n of names) out[n] = measure('named', n);
  return out;
})()`;

const profile = mkdtempSync(join(tmpdir(), 'fontprobe-'));
const child = spawn(chrome, ['--headless=new', `--remote-debugging-port=${port}`,
  `--user-data-dir=${profile}`, '--no-first-run', '--hide-scrollbars', 'about:blank'],
  { stdio: 'ignore' });

let cdp;
try {
  const deadline = Date.now() + 20000;
  let up = false;
  while (Date.now() < deadline) {
    try { await get('/json/version'); up = true; break; } catch { await new Promise((r) => setTimeout(r, 200)); }
  }
  if (!up) throw new Error('chrome did not open the debugging port');
  const targets = await get('/json/list');
  cdp = new Cdp(targets.find((t) => t.type === 'page').webSocketDebuggerUrl);
  await cdp.open();
  const res = await cdp.send('Runtime.evaluate', { expression: page, returnByValue: true });
  if (res.exceptionDetails) throw new Error(JSON.stringify(res.exceptionDetails));
  const r = res.result.value;

  console.log(`text=${JSON.stringify(text)} size=${size}`);
  const fallback = r[THEME_FAMILIES[0]];
  for (const [k, v] of Object.entries(r)) {
    const same = v.hash === fallback.hash ? '  <-- same glyphs' : '';
    console.log(`${k.padEnd(26)} w=${String(v.width).padStart(8)} asc=${String(v.asc).padStart(5)} `
      + `ink=${v.inkW}x${v.inkH}@(${v.minX},${v.minY})${same}`);
  }
  mkdirSync(resolve(here, '../../_local/refrender'), { recursive: true });
  writeFileSync(resolve(here, '../../_local/refrender/font_probe.json'),
    JSON.stringify({ text, size, r }, null, 2));
} finally {
  cdp?.close();
  child.kill();
}
