// aigo-re session recorder v4
//
// Append this block to resources/app/node_modules/node-hid/nodehid.js
// inside an unpacked app.asar so the official client logs every HID write and
// every HID read with a millisecond timestamp.
//
// Env: AIGO_REC_DIR (default C:\Users\RedContritio\aigo-re\session)
//      AIGO_REC_MAX (record cap per direction, default 400000)


/* ===== aigo-re session recorder v4 ===== */
(function () {
  const fs = require('fs');
  const path = require('path');
  const DIR = process.env.AIGO_REC_DIR || 'C:\\Users\\RedContritio\\aigo-re\\session';
  try { fs.mkdirSync(DIR, { recursive: true }); } catch (e) {}

  const d = new Date();
  const pad = (v) => String(v).padStart(2, '0');
  const tag = `${d.getFullYear()}${pad(d.getMonth() + 1)}${pad(d.getDate())}-`
    + `${pad(d.getHours())}${pad(d.getMinutes())}${pad(d.getSeconds())}`;
  const WBIN = path.join(DIR, `w-${tag}.bin`);
  const RBIN = path.join(DIR, `r-${tag}.bin`);
  const META = path.join(DIR, 'session.log');
  const MAX = Number(process.env.AIGO_REC_MAX || 400000);

  let t0 = Date.now();
  let nw = 0;
  let nr = 0;
  const wfd = fs.openSync(WBIN, 'a');
  const rfd = fs.openSync(RBIN, 'a');

  function meta(s) { try { fs.appendFileSync(META, s + '\n'); } catch (e) {} }
  function frame(buf) {
    const b = Buffer.from(buf);
    const hdr = Buffer.alloc(8);
    hdr.writeUInt32LE(Date.now() - t0, 0);
    hdr.writeUInt32LE(b.length, 4);
    return Buffer.concat([hdr, b]);
  }
  function recWrite(buf) {
    if (nw++ >= MAX) return;
    try { fs.writeSync(wfd, frame(buf)); } catch (e) {}
  }
  function recRead(buf) {
    if (nr++ >= MAX) return;
    try { fs.writeSync(rfd, frame(buf)); } catch (e) {}
  }

  function patchInstance(inst, desc) {
    if (!inst) return inst;
    const w = inst.write ? inst.write.bind(inst) : null;
    if (w) {
      inst.write = function (buf) { recWrite(buf); return w(buf); };
    } else {
      meta('!! no write on ' + desc);
    }
    const e = inst.emit.bind(inst);
    inst.emit = function (ev, ...args) {
      if (ev === 'data' && args[0]) recRead(args[0]);
      return e(ev, ...args);
    };
    meta(`patched ${desc} @ ${new Date().toISOString()}`);
    return inst;
  }

  const OrigHID = exports.HID;
  function WrappedHID() { return patchInstance(new OrigHID(...arguments), 'HID'); }
  Object.setPrototypeOf(WrappedHID, OrigHID);
  WrappedHID.prototype = OrigHID.prototype;
  WrappedHID.devices = OrigHID.devices;
  WrappedHID.devicesAsync = OrigHID.devicesAsync;
  WrappedHID.setDriverType = OrigHID.setDriverType;
  exports.HID = WrappedHID;

  const OrigAsync = exports.HIDAsync;
  if (OrigAsync) {
    function WrappedAsync() { throw new Error('use open()'); }
    Object.setPrototypeOf(WrappedAsync, OrigAsync);
    WrappedAsync.prototype = OrigAsync.prototype;
    WrappedAsync.open = async function (...a) { return patchInstance(await OrigAsync.open(...a), 'HIDAsync.open'); };
    WrappedAsync.devices = OrigAsync.devices;
    WrappedAsync.devicesAsync = OrigAsync.devicesAsync;
    exports.HIDAsync = WrappedAsync;
  }

  process.on('exit', () => { try { fs.closeSync(wfd); fs.closeSync(rfd); } catch (e) {} });
  meta(`=== recorder v4 ${tag} writes=${WBIN} reads=${RBIN} ===`);
})();
