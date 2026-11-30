// Measure where Chromium puts glyph ink for the official text widget styles.
//
// The official OSD renders each text/data widget as a plain div:
//
//   width: len*fontSize*(source=='Week'?1:0.6)px; height: fontSize px;
//   font-size, font-family, font-weight: bold?800:500, font-style,
//   writing-mode, color
//
// positioned at (x, y) in the theme canvas, which the app rasterises at 2x.
// GDI+ places `DrawString` ink somewhere else entirely, so the correction this
// probe measures is what the C# renderer needs to apply.
//
// Usage:
//   node text_probe.mjs [--port 9335] [--family "Microsoft YaHei"]

import { spawn } from 'node:child_process';
import { mkdtempSync, writeFileSync, mkdirSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import http from 'node:http';

const here = dirname(fileURLToPath(import.meta.url));
const argv = process.argv.slice(2);
const arg = (n, d) => { const i = argv.indexOf('--' + n); return i >= 0 ? argv[i + 1] : d; };
const port = Number(arg('port', '9335'));
const family = arg('family', 'Microsoft YaHei');
const chrome = arg('chrome', 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe');
const SCALE = 2;

const CASES = [
  { text: '02:14:19', size: 60 },
  { text: '02:14:24', size: 32 },
  { text: '2026-11-12', size: 32 },
  { text: '星期四', size: 24 },
  { text: 'AMD Ryzen 9 9950X3D', size: 16 },
  { text: '15%', size: 36 },
  { text: '52℃', size: 40 },
  { text: 'Thursday', size: 32 },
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

const page = `(async () => {
  const cases = ${JSON.stringify(CASES)};
  const family = ${JSON.stringify(family)};
  const out = [];
  for (const c of cases) {
    const div = document.createElement('div');
    div.textContent = c.text;
    div.style.cssText = [
      'text-wrap:nowrap',
      'width:' + (c.text.length * c.size * 0.6) + 'px',
      'height:' + c.size + 'px',
      'font-size:' + c.size + 'px',
      'font-family:"' + family + '"',
      'font-weight:500',
      'font-style:normal',
      'writing-mode:horizontal-tb',
      'color:#fff',
      'position:absolute',
      'left:0px',
      'top:0px',
      'line-height:normal',
    ].join(';');
    document.body.appendChild(div);
    const r = div.getBoundingClientRect();
    // rasterise the div through an SVG foreignObject to find real ink extents
    const w = Math.ceil(r.width) + 40, h = Math.ceil(c.size * 3);
    const svg = '<svg xmlns="http://www.w3.org/2000/svg" width="' + w + '" height="' + h + '">'
      + '<foreignObject x="20" y="20" width="' + (w - 20) + '" height="' + (h - 20) + '">'
      + '<div xmlns="http://www.w3.org/1999/xhtml" style="' + div.style.cssText
      + ';position:static;color:#fff">' + c.text.replace(/&/g, '&amp;').replace(/</g, '&lt;')
      + '</div></foreignObject></svg>';
    const img = new Image();
    const url = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg);
    await new Promise((res) => { img.onload = res; img.onerror = res; img.src = url; });
    const cv = document.createElement('canvas');
    cv.width = w * ${SCALE}; cv.height = h * ${SCALE};
    const x = cv.getContext('2d');
    x.drawImage(img, 0, 0, w * ${SCALE}, h * ${SCALE});
    const d = x.getImageData(0, 0, cv.width, cv.height).data;
    let minX = cv.width, maxX = -1, minY = cv.height, maxY = -1;
    for (let yy = 0; yy < cv.height; yy++) for (let xx = 0; xx < cv.width; xx++) {
      if (d[(yy * cv.width + xx) * 4 + 3] > 128) {
        if (xx < minX) minX = xx; if (xx > maxX) maxX = xx;
        if (yy < minY) minY = yy; if (yy > maxY) maxY = yy;
      }
    }
    out.push({
      text: c.text, size: c.size,
      divW: Math.round(r.width * 100) / 100, divH: Math.round(r.height * 100) / 100,
      inkX: maxX >= 0 ? minX - 20 * ${SCALE} : null,
      inkY: maxY >= 0 ? minY - 20 * ${SCALE} : null,
      inkW: maxX >= 0 ? maxX - minX + 1 : null,
      inkH: maxY >= 0 ? maxY - minY + 1 : null,
    });
    document.body.removeChild(div);
  }
  return out;
})()`;

const profile = mkdtempSync(join(tmpdir(), 'textprobe-'));
const child = spawn(chrome, ['--headless=new', `--remote-debugging-port=${port}`,
  `--force-device-scale-factor=${SCALE}`, `--user-data-dir=${profile}`, '--no-first-run',
  '--hide-scrollbars', 'about:blank'], { stdio: 'ignore' });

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
  const res = await cdp.send('Runtime.evaluate',
    { expression: page, returnByValue: true, awaitPromise: true });
  if (res.exceptionDetails) throw new Error(JSON.stringify(res.exceptionDetails));
  const rows = res.result.value;
  console.log(`family="${family}"  deviceScaleFactor=${SCALE}`);
  console.log(`${'text'.padEnd(22)} ${'size'.padStart(5)} ${'divW'.padStart(7)} ${'inkX'.padStart(5)} ${'inkY'.padStart(5)} ${'inkW'.padStart(5)} ${'inkH'.padStart(5)}`);
  for (const r of rows) {
    console.log(`${r.text.padEnd(22)} ${String(r.size).padStart(5)} ${String(r.divW).padStart(7)} `
      + `${String(r.inkX).padStart(5)} ${String(r.inkY).padStart(5)} ${String(r.inkW).padStart(5)} ${String(r.inkH).padStart(5)}`);
  }
  mkdirSync(resolve(here, '../../_local/refrender'), { recursive: true });
  writeFileSync(resolve(here, '../../_local/refrender/text_probe.json'),
    JSON.stringify({ family, scale: SCALE, rows }, null, 2));
} finally {
  cdp?.close();
  child.kill();
}
