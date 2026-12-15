// Drag-to-move and edge-resize in a real browser: the panel runs in an isolated headless Chrome against a fake Mac
// backend, driven by real CDP mouse input (pointerdown/move/up, pointer capture, hit testing, keyboard).
// Fixture only: the host ConfirmDialog is replaced by a stand-in with the same contract, and nothing reaches a real
// calendar. Run from the panel-test scratch dir (DEVELOPMENT.md), with react, react-dom and @playwright/test:
//     node browser-gestures.mjs ./plugin.mjs            (CHROME=<path> to override, EVIDENCE=<dir> for screenshots)
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { chromium } from '@playwright/test';

const here = process.cwd();
const pluginFile = path.resolve(process.argv[2] || './plugin.mjs');
const CHROME = process.env.CHROME || '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome';
const EVIDENCE = process.env.EVIDENCE || '';

// ---------- React for the page, offline: wrap the production CJS files into one ES module ----------
function vendor() {
  process.env.NODE_ENV = 'production';
  const req = createRequire(path.join(here, 'noop.js'));
  const specs = { react: 'react', 'react-jsx-runtime': 'react/jsx-runtime', 'react-dom-client': 'react-dom/client' };
  const mods = new Map();
  const visit = file => {
    if (mods.has(file)) return mods.get(file).id;
    const m = { id: mods.size, file, deps: {} };
    mods.set(file, m);
    m.code = fs.readFileSync(file, 'utf8');
    const r = createRequire(file);
    for (const [, spec] of m.code.matchAll(/require\(\s*['"]([^'"]+)['"]\s*\)/g)) {
      const abs = r.resolve(spec);
      m.deps[spec] = /\.(development|profiling)\.js$/.test(abs) ? -1 : visit(abs);
    }
    return m.id;
  };
  const entries = Object.fromEntries(Object.values(specs).map(s => [s, visit(req.resolve(s))]));
  const parts = ['const process = { env: { NODE_ENV: "production" } };', 'const defs = [], deps = [], cache = [];',
    'function load(id) { if (id < 0) throw new Error("dev build requested"); if (cache[id]) return cache[id].exports;',
    '  const m = { exports: {} }; cache[id] = m; defs[id](m, m.exports, s => load(deps[id][s])); return m.exports; }'];
  for (const m of mods.values()) parts.push(`deps[${m.id}] = ${JSON.stringify(m.deps)};\ndefs[${m.id}] = function (module, exports, require) {\n${m.code}\n};`);
  parts.push(`const entries = ${JSON.stringify(entries)};\nexport function req(spec) { return load(entries[spec]); }`);
  const files = { 'bundle.mjs': parts.join('\n') };
  for (const [name, spec] of Object.entries(specs)) {
    const keys = Object.keys(req(spec)).filter(k => k !== 'default' && /^[A-Za-z_$][\w$]*$/.test(k));
    files[`${name}.mjs`] = `import { req } from '/vendor/bundle.mjs';\nconst m = req(${JSON.stringify(spec)});\nexport default m;\nexport const { ${keys.join(', ')} } = m;\n`;
  }
  return files;
}

// ---------- page ----------
const INDEX = `<!doctype html><html><head><meta charset="utf-8"><title>Almanac gestures</title>
<style>html,body,#root{margin:0;height:100%;font-family:-apple-system,system-ui,sans-serif}
.confirm-backdrop{position:fixed;inset:0;background:rgba(0,0,0,.35);z-index:50}
.confirm{position:fixed;left:50%;top:30%;transform:translate(-50%,-30%);z-index:51;background:#fff;border-radius:10px;padding:16px 18px;width:420px;box-shadow:0 10px 40px rgba(0,0,0,.35)}
.confirm h3{margin:0 0 6px;font-size:15px}.confirm p{margin:0 0 12px;color:#444}.confirm-error{color:#b91c1c;margin:0 0 10px}
.confirm button{margin-left:8px;padding:5px 12px}</style>
<script type="importmap">{"imports":{"react":"/vendor/react.mjs","react/jsx-runtime":"/vendor/react-jsx-runtime.mjs",
"react-dom/client":"/vendor/react-dom-client.mjs","@hermes/plugin-sdk":"/sdk.mjs"}}</script>
<script>window.__errors=[];addEventListener('error',e=>__errors.push(String(e.message)));
addEventListener('unhandledrejection',e=>__errors.push(String(e.reason&&e.reason.message||e.reason)));</script>
</head><body><div id="root"></div><script type="module" src="/app.mjs"></script></body></html>`;

// Same contract as the host's ConfirmDialog (apps/desktop/src/components/ui/confirm-dialog.tsx): modal, focus on the
// confirm button, Enter confirms, Esc / Cancel / backdrop dismiss, dismissOnConfirm closes once onConfirm resolves,
// a throw keeps it open with the error inline.
const SDK = `export * from '/sdk-stub.mjs';
import React from 'react';
import { jsx, jsxs } from 'react/jsx-runtime';
export function ConfirmDialog({ open, onClose, onConfirm, title, description, confirmLabel = 'Confirm', destructive }) {
  const [busy, setBusy] = React.useState(false);
  const [error, setError] = React.useState(null);
  const ok = React.useRef(null);
  React.useEffect(() => { ok.current && ok.current.focus(); }, []);
  React.useEffect(() => {
    const k = ev => { if (ev.key === 'Escape' && !busy) { ev.preventDefault(); onClose(); } };
    document.addEventListener('keydown', k, true);
    return () => document.removeEventListener('keydown', k, true);
  }, [busy, onClose]);
  async function run() {
    if (busy) return;
    setBusy(true); setError(null);
    try { await onConfirm(); onClose(); } catch (e) { setError(e instanceof Error ? e.message : 'Failed'); setBusy(false); }
  }
  if (!open) return null;
  return jsxs('div', { children: [
    jsx('div', { className: 'confirm-backdrop', onClick: () => { if (!busy) onClose(); } }),
    jsxs('div', { className: 'confirm', role: 'alertdialog', 'aria-modal': 'true',
      onKeyDown: ev => { if (ev.key === 'Enter' && !busy && !destructive) { ev.preventDefault(); run(); } },
      children: [jsx('h3', { children: title }), description ? jsx('p', { className: 'confirm-desc', children: description }) : null,
        error ? jsx('div', { className: 'confirm-error', role: 'alert', children: error }) : null,
        jsxs('div', { style: { textAlign: 'right' }, children: [
          jsx('button', { type: 'button', className: 'confirm-cancel', disabled: busy, onClick: onClose, children: 'Cancel' }),
          jsx('button', { type: 'button', ref: ok, className: 'confirm-ok', disabled: busy, onClick: run, children: confirmLabel })] })] })] });
}
`;

// Fake Mac backend: applies updates only when the event is writable and the expect snapshot still matches.
const APP = `import plugin from '/plugin.mjs';
import { createRoot } from 'react-dom/client';
const pad = n => String(n).padStart(2, '0');
const iso = d => { const o = -d.getTimezoneOffset(), s = o >= 0 ? '+' : '-', a = Math.abs(o);
  return d.getFullYear() + '-' + pad(d.getMonth() + 1) + '-' + pad(d.getDate()) + 'T' + pad(d.getHours()) + ':' + pad(d.getMinutes()) + ':00' + s + pad(Math.floor(a / 60)) + ':' + pad(a % 60); };
const today = new Date(); today.setHours(0, 0, 0, 0);
const at = (h, m = 0, d = 0) => { const x = new Date(today); x.setDate(x.getDate() + d); x.setHours(h, m, 0, 0); return iso(x); };
window.__at = at;
const fail = (status, code, message) => new Error(status + ': ' + JSON.stringify({ detail: { code, message } }));
const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
const B = window.__backend = { calls: [], events: [
  { timeZone, id: 'E1', occurrence: at(10), title: 'Dentist', start: at(10), end: at(11), allDay: false, calendar: 'Personal', calendarId: 'p', color: '#3b82f6', account: 'iCloud', editable: true, recurring: false, attachments: 0 },
  { timeZone, id: 'E2', occurrence: at(13), title: 'Board meeting', start: at(13), end: at(14), allDay: false, calendar: 'Work', calendarId: 'w', color: '#ef4444', account: 'Exchange', editable: true, recurring: true, attachments: 0 },
  { id: 'E3', occurrence: at(16), title: 'Tokyo sync', start: at(16), end: at(16, 45), allDay: false, calendar: 'Shared', calendarId: 's', color: '#22c55e', account: 'Subscribed', editable: false, recurring: false, attachments: 0 },
  { id: 'E6', occurrence: at(8), title: 'Quick call', start: at(8), end: at(8, 10), allDay: false, calendar: 'Work', calendarId: 'w', color: '#ef4444', account: 'Exchange', editable: true, recurring: false, attachments: 0 },
  { id: 'E7', occurrence: at(9), title: 'Standup', start: at(9), end: at(9, 15), allDay: false, calendar: 'Work', calendarId: 'w', color: '#ef4444', account: 'Exchange', editable: true, recurring: false, attachments: 0 },
  { id: 'E5', occurrence: at(12, 0, 1), title: 'Lunch', start: at(12, 0, 1), end: at(13, 0, 1), allDay: false, calendar: 'Personal', calendarId: 'p', color: '#3b82f6', account: 'iCloud', editable: true, recurring: false, attachments: 0 },
  { id: 'E4', occurrence: at(0), title: 'Holiday', start: at(0), end: at(23, 59), allDay: true, calendar: 'Shared', calendarId: 's', color: '#22c55e', account: 'Subscribed', editable: false, recurring: false, attachments: 0 },
] };
const find = r => B.events.find(e => e.id === r.id && e.occurrence === r.occurrence);
const ctx = {
  storage: { _m: { 'almanac:view': 'days', 'almanac:count': 3, 'almanac:sidebar': false }, get(k) { return this._m[k]; }, set(k, v) { this._m[k] = v; } },
  registered: [], register(x) { this.registered.push(x); },
  async rest(p, opts = {}) {
    B.calls.push({ path: p, method: opts.method || 'GET', body: opts.body === undefined ? undefined : JSON.parse(JSON.stringify(opts.body)) });
    const [route, qs] = p.split('?'); const q = new URLSearchParams(qs || '');
    if (route === '/cal/status') return { ok: true, calendarAccess: true, reminderAccess: false };
    if (route === '/cal/calendars') return { default: 'Personal', calendars: [
      { id: 'p', title: 'Personal', account: 'iCloud', writable: true, color: '#3b82f6' }, { id: 'w', title: 'Work', account: 'Exchange', writable: true, color: '#ef4444' },
      { id: 's', title: 'Shared', account: 'Subscribed', writable: false, color: '#22c55e' }] };
    if (route === '/cal/events') { const s = new Date(q.get('start')), e = new Date(q.get('end'));
      return { events: B.events.filter(x => new Date(x.start) < e && new Date(x.end) > s).map(x => ({ ...x })) }; }
    if (route === '/cal/event') { const e = find({ id: q.get('id'), occurrence: q.get('occurrence') }); if (!e) throw fail(404, 'not_found', 'Not found.'); return { event: { ...e, notes: '' } }; }
    if (route === '/cal/attachments') return { attachments: [] };
    if (route === '/cal/templates') return { templates: [] };
    if (route === '/cal/events/update') {
      const b = opts.body, e = find(b.event || {});
      if (!e) throw fail(404, 'not_found', 'That event is gone.');
      if (!e.editable) throw fail(403, 'read_only', 'That calendar is read-only.');
      const x = b.expect || {};
      if (x.title !== e.title || +new Date(x.start) !== +new Date(e.start) || +new Date(x.end) !== +new Date(e.end)) throw fail(409, 'changed', 'The event changed on the Mac. Reload and try again.');
      if (b.fields.start) e.start = b.fields.start;
      if (b.fields.end) e.end = b.fields.end;
      return { event: { ...e } };
    }
    throw fail(404, 'not_found', 'No fake route ' + route);
  },
};
plugin.register(ctx);
createRoot(document.getElementById('root')).render(ctx.registered.find(r => r.area === 'routes').render());
`;

// ---------- server + Chrome ----------
function serve(files) {
  const server = http.createServer((rq, rs) => {
    const u = new URL(rq.url, 'http://x').pathname;
    const body = u === '/' ? INDEX : u === '/app.mjs' ? APP : u === '/sdk.mjs' ? SDK
      : u === '/sdk-stub.mjs' ? fs.readFileSync(path.join(here, 'sdk-stub.mjs'), 'utf8')
      : u === '/plugin.mjs' ? fs.readFileSync(pluginFile, 'utf8')
      : u.startsWith('/vendor/') ? files[u.slice(8)] : undefined;
    if (body === undefined) { rs.writeHead(404); rs.end(); return; }
    rs.writeHead(200, { 'content-type': u === '/' ? 'text/html' : 'text/javascript', 'cache-control': 'no-store' });
    rs.end(body);
  });
  return new Promise(r => server.listen(0, '127.0.0.1', () => r(server)));
}
const sleep = ms => new Promise(r => setTimeout(r, ms));
// ---------- checks ----------
let passes = 0, failures = 0;
const check = (name, ok, detail = '') => { if (ok) { passes++; console.log('PASS', name); } else { failures++; console.log('FAIL', name, detail); } };

const server = await serve(vendor());
let chrome;
try {
  chrome = await chromium.launch({ executablePath: CHROME, headless: true,
    args: ['--disable-background-networking', '--disable-sync', '--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1'] });
  const page = await chrome.newPage();
  const origin = `http://127.0.0.1:${server.address().port}`;
  await page.route('**/*', route => new URL(route.request().url()).origin === origin ? route.continue() : route.abort());
  const cdp = await page.context().newCDPSession(page);
  const send = (method, params) => cdp.send(method, params);
  const exceptions = [];
  cdp.on('Runtime.exceptionThrown', ({exceptionDetails: d}) => exceptions.push(d.exception?.description || d.text));
  // Headless pages are unfocused: without this, a key the page doesn't prevent goes to the browser and frames stop.
  await send('Emulation.setFocusEmulationEnabled', { enabled: true });
  await send('Runtime.enable'); await send('Page.enable');
  await send('Emulation.setDeviceMetricsOverride', { width: 1280, height: 900, deviceScaleFactor: 1, mobile: false });
  const js = async expr => { const r = await send('Runtime.evaluate', { expression: `(() => { ${expr} })()`, returnByValue: true, awaitPromise: true });
    if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description || r.exceptionDetails.text); return r.result.value; };
  const waitFor = async (expr, ms = 3000) => { const t = Date.now(); while (Date.now() - t < ms) { if (await js(expr)) return true; await sleep(25); } return false; };
  const frame = () => js('return new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => r(true))))');
  const shot = async name => { if (!EVIDENCE) return; fs.mkdirSync(EVIDENCE, { recursive: true });
    const { data } = await send('Page.captureScreenshot', { format: 'png' }); fs.writeFileSync(path.join(EVIDENCE, `${name}.png`), Buffer.from(data, 'base64')); };

  const mouse = (type, x, y, down = false, clickCount = 1) => send('Input.dispatchMouseEvent', { type, x, y, pointerType: 'mouse',
    button: type === 'mouseMoved' && !down ? 'none' : 'left', buttons: down ? 1 : 0, clickCount: type === 'mouseMoved' ? 0 : clickCount });
  const key = async k => { const code = { Escape: 27, Enter: 13 }[k];
    await send('Input.dispatchKeyEvent', { type: 'rawKeyDown', key: k, code: k, windowsVirtualKeyCode: code, nativeVirtualKeyCode: code });
    if (k === 'Enter') await send('Input.dispatchKeyEvent', { type: 'char', key: k, text: '\r', unmodifiedText: '\r' });
    await send('Input.dispatchKeyEvent', { type: 'keyUp', key: k, code: k, windowsVirtualKeyCode: code, nativeVirtualKeyCode: code }); };
  // Press, move in steps (one frame each), optional callback while still held, release.
  async function drag(x0, y0, x1, y1, { steps = 10, mid, releaseAt } = {}) {
    await mouse('mouseMoved', x0, y0); await mouse('mousePressed', x0, y0, true);
    for (let i = 1; i <= steps; i++) { await mouse('mouseMoved', x0 + (x1 - x0) * i / steps, y0 + (y1 - y0) * i / steps, true); await frame(); }
    if (mid) await mid();
    const [rx, ry] = releaseAt || [x1, y1];
    if (releaseAt) { await mouse('mouseMoved', rx, ry, true); await frame(); }
    await mouse('mouseReleased', rx, ry, false); await frame();
  }
  async function click(x, y, clickCount = 1) { await mouse('mouseMoved', x, y); await mouse('mousePressed', x, y, true, clickCount); await mouse('mouseReleased', x, y, false, clickCount); await frame(); }

  const EV = name => `[...document.querySelectorAll('.alm-ev')].find(n => n.querySelector('.t')?.textContent === ${JSON.stringify(name)})`;
  const info = name => js(`const n = ${EV(name)}; if (!n) return null; const r = n.getBoundingClientRect(), h = n.querySelector('.alm-handle');
    const hr = h && h.getBoundingClientRect(), cols = [...document.querySelectorAll('.alm-col')];
    return { x: r.left + r.width / 2, y: r.top + r.height / 2, top: parseFloat(n.style.top), height: parseFloat(n.style.height), transform: n.style.transform || '',
      cls: n.className, sub: n.querySelector('.s')?.textContent || '', col: cols.indexOf(n.closest('.alm-col')), colW: cols[0].getBoundingClientRect().width,
      handle: hr ? { x: hr.left + hr.width / 2, y: hr.top + hr.height / 2 } : null };`);
  const confirmText = () => js(`const c = document.querySelector('.confirm'); return c ? { title: c.querySelector('h3').textContent, desc: c.querySelector('.confirm-desc')?.textContent || '', error: c.querySelector('.confirm-error')?.textContent || '' } : null;`);
  const updates = () => js(`return __backend.calls.filter(c => c.path === '/cal/events/update')`);
  const center = sel => js(`const r = document.querySelector(${JSON.stringify(sel)}).getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2];`);
  const at = (h, m = 0, d = 0) => js(`return __at(${h}, ${m}, ${d})`);
  const fmt = (h, m = 0, d = 0) => js(`return new Date(__at(${h}, ${m}, ${d})).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })`);
  let round = 0;
  async function fresh() {
    await send('Page.navigate', { url: `http://127.0.0.1:${server.address().port}/?round=${++round}` });
    const ok = await waitFor(`return document.querySelectorAll('.alm-ev').length === 6 && document.querySelectorAll('.alm-col').length === 3`, 8000);
    if (!ok) throw new Error('panel did not render: ' + JSON.stringify(await js('return { body: document.body.innerText.slice(0, 300), errors: window.__errors }')));
    await frame();
  }

  // 1. Render: editable events get a bottom handle, the read-only one none.
  await fresh();
  const d0 = await info('Dentist'), b0 = await info('Board meeting'), t0 = await info('Tokyo sync');
  check('render: editable events have a resize handle, read-only has none', d0.handle && b0.handle && !t0.handle && t0.cls.includes(' ro'), JSON.stringify({ d0, t0 }));
  check('render: Dentist at 10:00 in today’s column', d0.col === 0 && d0.top === 10 * 44, JSON.stringify(d0));

  // 2. A tap selects; nothing is written.
  await click(d0.x, d0.y);
  check('tap opens details and writes nothing', await waitFor(`return document.querySelector('.alm-side h2')?.textContent === 'Dentist'`) && !(await confirmText()) && !(await updates()).length);

  // 3. Move, preview while held, Cancel restores and writes nothing.
  await fresh();
  let d = await info('Dentist'), mid;
  await drag(d.x, d.y, d.x, d.y + 44, { mid: async () => { mid = await info('Dentist'); await shot('move-preview'); } });
  check('move: preview follows the pointer while held', mid.cls.includes('drag') && mid.top === 11 * 44 && mid.sub.startsWith(await fmt(11)), JSON.stringify(mid));
  let c = await confirmText();
  check('move: release asks to confirm the move', c && c.title === 'Move “Dentist”?' && c.desc.includes(await fmt(11)) && c.desc.includes(await fmt(12)), JSON.stringify(c));
  await shot('move-confirm');
  await click(...await center('.confirm-cancel'));
  d = await info('Dentist');
  check('move: Cancel closes, writes nothing, event stays at 10:00', !(await confirmText()) && !(await updates()).length && d.top === 10 * 44 && d.col === 0 && !d.cls.includes('drag'), JSON.stringify(d));

  // 4. Move across a day boundary and confirm; the Mac gets the reviewed snapshot and the grid shows the new slot.
  d = await info('Dentist');
  await drag(d.x, d.y, d.x + d.colW, d.y + 22, { mid: async () => { mid = await info('Dentist'); } });
  check('move: day shift previews one column over', Math.abs(parseFloat(/translateX\(([-\d.]+)px\)/.exec(mid.transform)?.[1]) - d.colW) < 0.5, JSON.stringify({ t: mid.transform, colW: d.colW }));
  c = await confirmText();
  check('move: confirm describes next day 10:30', c && c.desc.includes(await fmt(10, 30, 1)), JSON.stringify(c));
  await click(...await center('.confirm-ok'));
  await waitFor(`return !document.querySelector('.confirm')`);
  let u = await updates();
  const exp1 = { event: { id: 'E1', occurrence: await at(10) }, expect: { title: 'Dentist', start: await at(10), end: await at(11) }, fields: { start: await at(10, 30, 1), end: await at(11, 30, 1) } };
  check('move: one update with ref, expect snapshot and new start/end', u.length === 1 && JSON.stringify(u[0].body) === JSON.stringify(exp1), JSON.stringify(u));
  check('move: grid shows Dentist next day at 10:30, toast shown', await waitFor(`const n = ${EV('Dentist')}; const cols = [...document.querySelectorAll('.alm-col')];
    return n && cols.indexOf(n.closest('.alm-col')) === 1 && parseFloat(n.style.top) === 10.5 * 44 && document.querySelector('.alm-toast')?.textContent === 'Moved “Dentist”'`),
    JSON.stringify(await info('Dentist')));
  check('move: backend state changed', await js(`const e = __backend.events.find(e => e.id === 'E1'); return e.start === __at(10, 30, 1) && e.end === __at(11, 30, 1)`));
  await shot('move-done');

  // 5. Resize from the bottom edge; Escape in the dialog cancels.
  await fresh();
  let b = await info('Board meeting');
  await drag(b.handle.x, b.handle.y, b.handle.x, b.handle.y + 22, { mid: async () => { mid = await info('Board meeting'); await shot('resize-preview'); } });
  check('resize: preview grows the end, start fixed', mid.cls.includes('drag') && mid.top === 13 * 44 && mid.height === 1.5 * 44 - 2, JSON.stringify(mid));
  c = await confirmText();
  check('resize: release asks to change the end of this occurrence', c && c.title === 'Change the end of “Board meeting”?' && c.desc.includes('(this occurrence only)') && c.desc.includes(await fmt(14, 30)), JSON.stringify(c));
  await key('Escape'); await frame();
  b = await info('Board meeting');
  check('resize: Escape closes, writes nothing, height restored', !(await confirmText()) && !(await updates()).length && b.height === 44 - 2, JSON.stringify(b));

  // 6. Resize and confirm: only the end is sent.
  await drag(b.handle.x, b.handle.y, b.handle.x, b.handle.y + 44);
  await click(...await center('.confirm-ok'));
  await waitFor(`return !document.querySelector('.confirm')`);
  u = await updates();
  const exp2 = { event: { id: 'E2', occurrence: await at(13) }, expect: { title: 'Board meeting', start: await at(13), end: await at(14) }, fields: { end: await at(15) } };
  check('resize: one update with only the new end', u.length === 1 && JSON.stringify(u[0].body) === JSON.stringify(exp2), JSON.stringify(u));
  check('resize: grid shows 13:00–15:00, toast shown', await waitFor(`const n = ${EV('Board meeting')}; return n && parseFloat(n.style.top) === 13 * 44 && parseFloat(n.style.height) === 2 * 44 - 2
    && document.querySelector('.alm-toast')?.textContent === 'Updated “Board meeting”'`), JSON.stringify(await info('Board meeting')));

  // 7. Shrinking past the start clamps to 15 minutes; Enter confirms.
  await fresh();
  b = await info('Board meeting');
  await drag(b.handle.x, b.handle.y, b.handle.x, b.handle.y - 88, { mid: async () => { mid = await info('Board meeting'); } });
  check('resize: shrinking clamps the preview to the minimum', mid.top === 13 * 44 && mid.height === 16, JSON.stringify(mid));
  c = await confirmText();
  check('resize: confirm shows a 15-minute event', c && c.desc.endsWith(`${await fmt(13)} – ${await fmt(13, 15)} (this occurrence only)`), JSON.stringify(c));
  await key('Enter');
  await waitFor(`return !document.querySelector('.confirm')`);
  u = await updates();
  check('resize: Enter confirms; end = start + 15 min', u.length === 1 && u[0].body.fields.end === await at(13, 15) && !('start' in u[0].body.fields), JSON.stringify(u));

  // 8. Read-only events don't drag; release opens details; nothing is written.
  await fresh();
  const t = await info('Tokyo sync');
  await drag(t.x, t.y, t.x + 40, t.y + 88, { mid: async () => { mid = await info('Tokyo sync'); } });
  check('read-only: no drag preview', !mid.cls.includes('drag') && mid.top === t.top && !mid.transform, JSON.stringify(mid));
  check('read-only: released elsewhere, nothing opens or is written', !(await confirmText()) && !(await updates()).length && !(await js(`return !!document.querySelector('.alm-side')`)));
  await drag(t.x, t.y, t.x, t.y + 10, { steps: 3 });
  check('read-only: a drag ending on the event opens details as read-only, no confirm, no write', !(await confirmText()) && !(await updates()).length
    && await waitFor(`const s = document.querySelector('.alm-side'); return s && s.textContent.includes('Tokyo sync') && s.textContent.includes('(read-only)')`));

  // 9. Escape while held cancels the drag at once; the release then writes nothing.
  await fresh();
  d = await info('Dentist');
  let afterEsc;
  await drag(d.x, d.y, d.x, d.y + 88, { mid: async () => { await key('Escape'); await frame(); afterEsc = await info('Dentist'); } });
  check('Escape while dragging restores the event immediately', afterEsc.top === 10 * 44 && !afterEsc.cls.includes('drag'), JSON.stringify(afterEsc));
  check('Escape while dragging: no confirm, no write', !(await confirmText()) && !(await updates()).length);

  // 10. Pointer capture: release over another event or outside the grid still ends this drag.
  await fresh();
  d = await info('Dentist'); b = await info('Board meeting');
  await drag(d.x, d.y, b.x, b.y);
  c = await confirmText();
  check('release over another event confirms the dragged one', c && c.title === 'Move “Dentist”?' && c.desc.includes(`→  `) && c.desc.includes(await fmt(13)), JSON.stringify(c));
  await click(...await center('.confirm-cancel'));
  d = await info('Dentist');
  const bar = await center('.alm-bar');
  await drag(d.x, d.y, d.x, d.y + 44, { releaseAt: [d.x, bar[1]] });
  c = await confirmText();
  const dy = bar[1] - d.y, mins = Math.round(dy / 44 * 60 / 15) * 15;
  check('release over the toolbar (outside the grid) still confirms', c && c.title === 'Move “Dentist”?' && c.desc.includes(await fmt(10, mins)), JSON.stringify({ c, mins }));
  await click(...await center('.confirm-backdrop'));
  check('backdrop click dismisses; still nothing written', !(await confirmText()) && !(await updates()).length);

  // 11. A wobble below one snap step neither writes nor asks.
  d = await info('Dentist');
  await drag(d.x, d.y, d.x + 2, d.y + 5, { steps: 3 });
  check('sub-snap wobble: no confirm, no write', !(await confirmText()) && !(await updates()).length);

  // 12. Double-click selects no text, and the next drag still works.
  d = await info('Dentist');
  await click(d.x, d.y, 1); await click(d.x, d.y, 2);
  check('double-click on an event selects no text', await js(`return getSelection().toString() === ''`));
  await drag(d.x, d.y, d.x, d.y + 44);
  check('drag after a double-click still asks to confirm', (await confirmText())?.title === 'Move “Dentist”?');
  await click(...await center('.confirm-cancel'));

  // 13. The Mac refuses a stale snapshot: dialog stays with the reason, the event keeps its place.
  await js(`__backend.events.find(e => e.id === 'E1').title = 'Dentist (moved by phone)'; return true`);
  d = await info('Dentist');
  await drag(d.x, d.y, d.x, d.y + 44);
  await click(...await center('.confirm-ok'));
  check('stale snapshot: dialog stays open with the Mac’s reason', await waitFor(`return document.querySelector('.confirm-error')?.textContent.includes('changed on the Mac')`), JSON.stringify(await confirmText()));
  check('stale snapshot: backend unchanged', await js(`const e = __backend.events.find(e => e.id === 'E1'); return e.start === __at(10) && e.end === __at(11)`));
  await click(...await center('.confirm-cancel'));
  check('stale snapshot: grid refreshes to the Mac’s version at 10:00', await waitFor(`const n = ${EV('Dentist (moved by phone)')}; return n && parseFloat(n.style.top) === 10 * 44`));

  // 14. Shrinking an event already at (or under) the 15-minute minimum is not a change: no dialog, no write,
  //     and the short one is never lengthened by an upward drag.
  await fresh();
  const s0 = await info('Standup');
  await drag(s0.handle.x, s0.handle.y, s0.handle.x, s0.handle.y - 22, { mid: async () => { mid = await info('Standup'); } });
  check('resize: shrinking a 15-minute event keeps its preview', mid.top === 9 * 44 && mid.height === s0.height, JSON.stringify({ s0, mid }));
  check('resize: shrinking a 15-minute event asks nothing, writes nothing', !(await confirmText()) && !(await updates()).length, JSON.stringify(await confirmText()));
  const dismiss = async () => { if (await confirmText()) await click(...await center('.confirm-cancel')); };
  await dismiss();
  const q0 = await info('Quick call');
  await drag(q0.handle.x, q0.handle.y, q0.handle.x, q0.handle.y - 22);
  check('resize: shrinking a 10-minute event never lengthens it', !(await confirmText()) && !(await updates()).length, JSON.stringify(await confirmText()));
  await dismiss();
  await drag(q0.handle.x, q0.handle.y, q0.handle.x, q0.handle.y + 11);
  c = await confirmText();
  check('resize: a short event still grows by the dragged step', c && c.desc.endsWith(`${await fmt(8)} – ${await fmt(8, 25)}`), JSON.stringify(c));
  await click(...await center('.confirm-cancel'));
  check('resize: and Cancel leaves it untouched', !(await confirmText()) && !(await updates()).length);

  check('no page errors or uncaught exceptions', !exceptions.length && !(await js('return window.__errors.length')), JSON.stringify({ exceptions, errors: await js('return window.__errors') }));
  console.log(`chrome ${await cdp.send('Browser.getVersion').then(v => v.product)}`);
} finally {
  await chrome?.close();
  server.close();
}
console.log(`\n${passes} passed, ${failures} failed`);
process.exit(failures ? 1 : 0);
