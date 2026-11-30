#!/usr/bin/env node
// Minimal Chrome DevTools Protocol client for driving an Electron app.
//
// Usage:
//   node cdp.mjs targets [--port 9222]
//   node cdp.mjs eval --match <url-substring> [--await] "<expression>"
//   node cdp.mjs eval --match <url-substring> --file <script.js> [--await]
//   node cdp.mjs call --match <url-substring> --method <Domain.method> [--params '<json>']
//   node cdp.mjs drag --match <m> --from X,Y --to X,Y [--steps 8] [--hold 40]
//   node cdp.mjs click --match <m> --at X,Y
//
// Every network wait is bounded (--timeout ms, default 15000), so a target that stopped
// answering fails the command instead of hanging the shell.

import http from 'node:http';

// Flags that never take a value: without this set, `--await "<expr>"` consumed the
// expression as the flag's argument and the command failed with "expression is required".
const BOOLEAN_FLAGS = new Set(['await', 'json', 'help', 'quiet']);

function getJson(url, timeoutMs) {
  return new Promise((resolve, reject) => {
    const req = http.get(url, (res) => {
      let body = '';
      res.setEncoding('utf8');
      res.on('data', (c) => { body += c; });
      res.on('end', () => {
        try { resolve(JSON.parse(body)); } catch (e) { reject(new Error(`bad json from ${url}: ${e.message}`)); }
      });
    });
    req.setTimeout(timeoutMs, () => req.destroy(new Error(`timeout: GET ${url} after ${timeoutMs} ms`)));
    req.on('error', reject);
  });
}

function parseArgs(argv) {
  const out = { _: [] };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    if (!a.startsWith('--')) { out._.push(a); continue; }
    const key = a.slice(2);
    if (BOOLEAN_FLAGS.has(key)) { out[key] = true; continue; }
    const next = argv[i + 1];
    if (next === undefined || next.startsWith('--')) { out[key] = true; }
    else { out[key] = next; i++; }
  }
  return out;
}

class Cdp {
  constructor(wsUrl, timeoutMs) {
    this.wsUrl = wsUrl;
    this.timeoutMs = timeoutMs;
    this.id = 0;
    this.pending = new Map();
  }

  open() {
    return new Promise((resolve, reject) => {
      this.ws = new WebSocket(this.wsUrl);
      const timer = setTimeout(
        () => reject(new Error(`timeout: ws open after ${this.timeoutMs} ms`)),
        this.timeoutMs,
      );
      this.ws.addEventListener('open', () => { clearTimeout(timer); resolve(); });
      this.ws.addEventListener('error', (e) => {
        clearTimeout(timer);
        reject(new Error('ws error: ' + (e.message || 'unknown')));
      });
      this.ws.addEventListener('message', (ev) => {
        let msg;
        try { msg = JSON.parse(ev.data); } catch { return; }
        if (!msg.id || !this.pending.has(msg.id)) return;
        const { resolve: res, reject: rej } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        if (msg.error) rej(new Error(JSON.stringify(msg.error)));
        else res(msg.result);
      });
    });
  }

  send(method, params = {}) {
    const id = ++this.id;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.ws.send(JSON.stringify({ id, method, params }));
      setTimeout(() => {
        if (this.pending.has(id)) {
          this.pending.delete(id);
          reject(new Error(`timeout: ${method} after ${this.timeoutMs} ms`));
        }
      }, this.timeoutMs);
    });
  }

  close() {
    try { this.ws.close(); } catch { /* already closed */ }
    this.pending.clear();
  }
}

/// Argument parsing is checkable without a browser; `selftest` runs before any I/O.
function selftest() {
  const checks = [];
  const check = (name, cond) => { checks.push([name, !!cond]); };

  const a = parseArgs(['eval', '--match', 'app', '--await', '1+1']);
  check('await_keeps_expression', a.await === true && a._[1] === '1+1');
  check('match_takes_value', a.match === 'app');

  const b = parseArgs(['call', '--match', 'x', '--params', '{"a":1}']);
  check('params_takes_value', b.params === '{"a":1}');

  const c = parseArgs(['eval', '--match', 'x', '--await']);
  check('trailing_await_is_flag', c.await === true && c._.length === 1);

  const d = parseArgs(['drag', '--from', '1,2', '--to', '3,4', '--steps', '4']);
  check('drag_numbers', d.from === '1,2' && d.steps === '4');

  let ok = true;
  for (const [name, pass] of checks) {
    console.log(`  ${name}=${pass ? 1 : 0}`);
    if (!pass) ok = false;
  }
  console.log(ok ? 'cdp-selftest: PASS' : 'cdp-selftest: FAIL');
  return ok;
}

async function main() {
  const args = parseArgs(process.argv.slice(2));
  const cmd = args._[0];
  const port = args.port || 9222;
  const timeout = Number(args.timeout || 15000);
  const base = `http://127.0.0.1:${port}`;

  if (cmd === 'selftest') {
    if (!selftest()) process.exitCode = 1;
    return;
  }

  const list = await getJson(`${base}/json/list`, timeout);

  if (!cmd || cmd === 'targets') {
    for (const t of list) {
      console.log(`${String(t.type).padEnd(8)} ${String(t.title).slice(0, 40).padEnd(42)} ${t.url}`);
    }
    return;
  }

  const match = args.match;
  if (!match) throw new Error('--match is required');
  const target = list.find((t) => (t.url || '').includes(match) || (t.title || '').includes(match));
  if (!target) throw new Error(`no target matching ${match} among:\n` + list.map((t) => '  ' + t.url).join('\n'));

  const cdp = new Cdp(target.webSocketDebuggerUrl, timeout);
  await cdp.open();
  try {
    if (cmd === 'eval') {
      let expression = args._[1];
      if (args.file) {
        expression = await (await import('node:fs/promises')).readFile(args.file, 'utf8');
      }
      if (expression === undefined) throw new Error('expression is required');
      const res = await cdp.send('Runtime.evaluate', {
        expression,
        awaitPromise: args.await === true,
        returnByValue: true,
        userGesture: true,
      });
      if (res.exceptionDetails) {
        console.error('EXCEPTION', JSON.stringify(res.exceptionDetails, null, 2));
        process.exitCode = 1;
        return;
      }
      const v = res.result?.value;
      console.log(typeof v === 'string' ? v : JSON.stringify(v, null, 2));
    } else if (cmd === 'call') {
      if (!args.method) throw new Error('--method is required');
      const params = args.params ? JSON.parse(args.params) : {};
      const res = await cdp.send(args.method, params);
      console.log(JSON.stringify(res, null, 2));
    } else if (cmd === 'drag') {
      const [fx, fy] = String(args.from).split(',').map(Number);
      const [tx, ty] = String(args.to).split(',').map(Number);
      if ([fx, fy, tx, ty].some((n) => !Number.isFinite(n))) {
        throw new Error('--from and --to must be "X,Y" with numbers');
      }
      const steps = Number(args.steps || 8);
      const hold = Number(args.hold || 40);
      const mouse = (type, x, y, button) => cdp.send('Input.dispatchMouseEvent', {
        type, x, y, button: button || 'left',
        buttons: type === 'mouseReleased' ? 0 : 1,
        clickCount: type === 'mouseMoved' ? 0 : 1,
        pointerType: 'mouse',
      });
      await mouse('mousePressed', fx, fy);
      await new Promise((r) => setTimeout(r, hold));
      for (let i = 1; i <= steps; i++) {
        await mouse('mouseMoved', fx + ((tx - fx) * i) / steps, fy + ((ty - fy) * i) / steps);
        await new Promise((r) => setTimeout(r, 16));
      }
      await mouse('mouseReleased', tx, ty);
      console.log(`dragged (${fx},${fy}) -> (${tx},${ty}) in ${steps} steps`);
    } else if (cmd === 'click') {
      const [x, y] = String(args.at).split(',').map(Number);
      if (!Number.isFinite(x) || !Number.isFinite(y)) throw new Error('--at must be "X,Y" with numbers');
      const press = { x, y, button: 'left', pointerType: 'mouse', clickCount: 1 };
      await cdp.send('Input.dispatchMouseEvent', { type: 'mousePressed', buttons: 1, ...press });
      await new Promise((r) => setTimeout(r, 40));
      await cdp.send('Input.dispatchMouseEvent', { type: 'mouseReleased', buttons: 0, ...press });
      console.log(`clicked (${x},${y})`);
    } else {
      throw new Error(`unknown command ${cmd}`);
    }
  } finally {
    cdp.close();
  }
}

main().catch((e) => {
  console.error('ERROR', e.message);
  process.exitCode = 1;
});
