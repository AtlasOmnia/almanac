// Test-only real browser-hosted Hermes shell + unchanged Almanac plugin.
// Dependencies are reused read-only. No installs, CLI bootstrap, native calendar or inference.
import fs from 'node:fs';
import path from 'node:path';
import net from 'node:net';
import { spawn } from 'node:child_process';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import assert from 'node:assert/strict';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const CLONE = path.resolve(HERE, '../../../..');
const CACHE = process.env.WEBVIEW_SCRATCH;
assert(CACHE && path.isAbsolute(CACHE), 'WEBVIEW_SCRATCH must name an owned scratch directory');
const CORE = process.env.WEBVIEW_CORE || path.join(CACHE, 'core');
const DIST = process.env.WEBVIEW_DIST || path.join(CACHE, 'dist-webapp');
const PYTHON = process.env.WEBVIEW_PYTHON || 'python3';
const require = createRequire(process.env.WEBVIEW_NODE_DEPS || path.join(CORE, 'apps/desktop/package.json'));
const { chromium, expect } = require('@playwright/test');
fs.mkdirSync(path.join(CLONE, '.webview-runtime'), { recursive: true });
const run = fs.mkdtempSync(path.join(CLONE, '.webview-runtime/run-'));
const home = path.join(run, 'home');
const hermesHome = path.join(home, '.hermes');
const evidence = path.join(run, 'evidence');
fs.mkdirSync(evidence, { recursive: true });
fs.mkdirSync(hermesHome, { recursive: true });
fs.mkdirSync(path.join(CACHE, 'tmp'), { recursive: true });
const port = await new Promise(resolve => { const s = net.createServer(); s.listen(0, '127.0.0.1', () => { const p = s.address().port; s.close(() => resolve(p)); }); });
const config = `model:\n  provider: mock\n  default: mock-model\nproviders:\n  mock:\n    api: http://127.0.0.1:1/v1\n    name: Mock\n    api_mode: chat_completions\n    key_env: MOCK_API_KEY\n    context_length: 64000\n    models:\n      mock-model: {}\nauxiliary:\n  title_generation:\n    enabled: false\napprovals:\n  mode: manual\nwebapp:\n  enabled: true\n  host: 127.0.0.1\n  port: ${port}\n`;
fs.writeFileSync(path.join(hermesHome, 'config.yaml'), config);
fs.writeFileSync(path.join(hermesHome, '.env'), 'MOCK_API_KEY=synthetic-webview-fixture-only\n');
fs.writeFileSync(path.join(hermesHome, 'ui-preferences.json'), JSON.stringify({ version: 1, generation: 'webview-fixture', revision: 1, values: {
  'hermes.desktop.guidance.v1': JSON.stringify({ firstTimeSplash: 'seen', renameSplash: 'not_applicable' })
} }));
fs.mkdirSync(path.join(hermesHome, 'profiles', 'fixture-work'), { recursive: true });
fs.writeFileSync(path.join(hermesHome, 'profiles', 'fixture-work', 'config.yaml'), config);
fs.writeFileSync(path.join(hermesHome, 'profiles', 'fixture-work', '.env'), 'MOCK_API_KEY=synthetic-webview-fixture-only\n');
const plugin = path.join(hermesHome, 'desktop-plugins', 'almanac');
fs.mkdirSync(plugin, { recursive: true });
fs.copyFileSync(path.join(HERE, '..', 'plugin.js'), path.join(plugin, 'plugin.js'));
const env = { PATH: '/opt/homebrew/bin:/usr/bin:/bin:/usr/sbin:/sbin', LANG: 'en_US.UTF-8', HOME: home,
  HERMES_HOME: hermesHome, HERMES_KANBAN_HOME: path.join(run, 'kanban'), HERMES_GATEWAY_LOCK_DIR: path.join(run, 'locks'),
  TMPDIR: path.join(CACHE, 'tmp'), PYTHONDONTWRITEBYTECODE: '1', PYTHONPYCACHEPREFIX: path.join(CACHE, 'pycache'),
  WEBVIEW_CORE: CORE, WEBVIEW_DIST: DIST, WEBVIEW_RUN: run, GIT_NO_LAZY_FETCH: '1' };
const log = fs.openSync(path.join(run, 'peer.log'), 'w');
const peer = spawn(PYTHON, ['-B', path.join(HERE, 'webapp-peer.py')], { cwd: CORE, env, stdio: ['ignore', log, log] });
fs.closeSync(log);
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
async function wait(predicate, label, timeout = 30000) { const end = Date.now() + timeout; while (Date.now() < end) { if (await predicate()) return; if (peer.exitCode !== null) throw new Error(`peer exited ${peer.exitCode}; see ${run}/peer.log`); await sleep(50); } throw new Error(`timeout: ${label}`); }
async function command(action) { const response = path.join(run, 'response.json'); fs.rmSync(response, { force: true }); fs.writeFileSync(path.join(run, 'request.json'), JSON.stringify({ action })); await wait(() => fs.existsSync(response), action); const r = JSON.parse(fs.readFileSync(response)); fs.rmSync(response); assert(r.ok, `${action} failed`); return r.result; }
const results = [];
async function check(name, action) {
  if (process.env.WEBVIEW_ONLY && !name.includes(process.env.WEBVIEW_ONLY) && !name.startsWith('normal private-webapp') && !name.startsWith('no page exceptions')) {
    results.push({ name, status: 'NOT_RUN', reason: 'focused follow-up; prior cohorts retained' }); return;
  }
  if (process.env.WEBVIEW_PHASE === 'lifecycle' && /Almanac loads|drag previews|confirmed drag|edge resize|reload retains/.test(name)) {
    results.push({ name, status: 'NOT_RUN', reason: 'gesture cohort already recorded separately; lifecycle-only run' }); return;
  }
  try { const detail = await action(); results.push({ name, status: 'PASS', detail }); console.log('PASS', name); }
  catch (error) { results.push({ name, status: 'FAIL', error: String(error) }); console.log('FAIL', name, String(error)); process.exitCode = 1; }
}
let browser, page;
try {
  await wait(() => fs.existsSync(path.join(run, 'ready.json')), 'listener ready', 60000);
  const { origin } = JSON.parse(fs.readFileSync(path.join(run, 'ready.json')));
  browser = await chromium.launch({ executablePath: process.env.CHROME || '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
    headless: true, env: { ...env }, args: ['--disable-background-networking', '--disable-component-update', '--disable-sync', '--disable-extensions', '--no-first-run', '--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1'] });
  const context = await browser.newContext({ viewport: { width: 1440, height: 1000 } });
  const errors = [], calls = [], outside = [];
  await context.route('**/*', async route => { if (new URL(route.request().url()).origin !== origin) { outside.push(new URL(route.request().url()).origin); await route.abort(); } else await route.continue(); });
  page = await context.newPage();
  page.on('pageerror', e => errors.push(String(e)));
  // Standard request fixture: only the calendar transport is fake. The shell, SDK,
  // plugin loader, auth, socket-ticket and session RPC are the real copied Hermes build.
  const pad = n => String(n).padStart(2, '0');
  const today = new Date(); today.setHours(0,0,0,0);
  const at = (h, m = 0) => { const d = new Date(today); d.setHours(h,m,0,0); const offset = -d.getTimezoneOffset(); return `${d.getFullYear()}-${pad(d.getMonth()+1)}-${pad(d.getDate())}T${pad(h)}:${pad(m)}:00${offset < 0 ? '-' : '+'}${pad(Math.floor(Math.abs(offset)/60))}:${pad(Math.abs(offset)%60)}`; };
  const event = { id: 'fixture-event', occurrence: at(10), title: 'Fixture Dentist', start: at(10), end: at(11), allDay: false, calendar: 'Fixture Personal', calendarId: 'fixture-personal', color: '#3b82f6', account: 'Synthetic', editable: true, recurring: false, attachments: 0, timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone };
  await context.route('**/api/plugins/almanac/**', async route => {
    const rq = route.request(), url = new URL(rq.url()), p = url.pathname.split('/almanac')[1], body = rq.postDataJSON();
    calls.push({ path: p, method: rq.method(), profile: url.searchParams.get('profile'), body });
    let data;
    if (p === '/cal/status') data = { ok: true, calendarAccess: true, reminderAccess: false };
    else if (p === '/cal/calendars') data = { default: 'Fixture Personal', calendars: [{ id: 'fixture-personal', title: 'Fixture Personal', account: 'Synthetic', writable: true, color: '#3b82f6' }] };
    else if (p === '/cal/events') data = { events: [event] };
    else if (p === '/cal/event') data = { event: { ...event, notes: '' } };
    else if (p === '/cal/templates') data = { templates: [] };
    else if (p === '/cal/attachments') data = { attachments: [] };
    else if (p === '/cal/events/update') {
      assert.equal(rq.method(), 'POST'); assert.equal(body.event.id, event.id);
      assert.equal(body.expect.title, event.title); assert.equal(+new Date(body.expect.start), +new Date(event.start)); assert.equal(+new Date(body.expect.end), +new Date(event.end));
      Object.assign(event, body.fields); data = { event };
    } else throw new Error(`Unexpected calendar fixture route ${p}`);
    await route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(data) });
  });
  await check('normal private-webapp sign-in uses a printed one-use launch link', async () => {
    const { url } = await command('launch');
    await page.goto(url);
    await expect(page.locator('[data-slot="global-nav"]')).toBeVisible({ timeout: 60000 });
    await expect(page.getByRole('heading', { name: 'Sign in to Hermes' })).toHaveCount(0);
    assert.equal(await page.evaluate(() => window.__HERMES_UI_SURFACE__), 'webapp');
    await page.screenshot({ path: path.join(evidence, 'signed-in.png') });
    return { surface: 'real webapp', launchFragmentRemoved: !page.url().includes('#ticket=') };
  });
  await check('Almanac loads through the actual host plugin loader and SDK', async () => {
    const nav = page.getByRole('button', { name: 'Calendar', exact: true });
    await expect(nav).toBeVisible({ timeout: 20000 }); await nav.click();
    await expect(page.locator('.alm-ev .t').filter({ hasText: 'Fixture Dentist' }).first()).toBeVisible({ timeout: 20000 });
    await page.screenshot({ path: path.join(evidence, 'almanac.png') });
    return { calendarRequests: calls.length, actualConfirmDialog: true };
  });
  const tile = page.locator('.alm-ev').filter({ has: page.locator('.t', { hasText: 'Fixture Dentist' }) }).first();
  const writes = () => calls.filter(c => c.method === 'POST');
  async function drag(locator, dy, preview) {
    await locator.scrollIntoViewIfNeeded(); const r = await locator.boundingBox(); assert(r);
    const x = r.x + r.width / 2, y = r.y + r.height / 2;
    await page.mouse.move(x, y); await page.mouse.down();
    await page.mouse.move(x, y + dy, { steps: 12 });
    if (preview) await preview();
    await page.mouse.up();
  }
  if (process.env.WEBVIEW_PHASE !== 'lifecycle') await page.locator('.alm-bar').getByRole('button', { name: 'Day', exact: true }).click();
  await check('drag previews; Cancel through the real host dialog sends no update', async () => {
    await drag(tile, 44, async () => { await expect(tile).toHaveClass(/drag/); assert.equal(writes().length, 0); });
    const dialog = page.getByRole('dialog', { name: 'Move “Fixture Dentist”?' });
    await expect(dialog).toBeVisible(); assert.equal(writes().length, 0);
    await page.screenshot({ path: path.join(evidence, 'move-confirm.png') });
    await dialog.getByRole('button', { name: 'Cancel', exact: true }).click();
    await expect(dialog).toHaveCount(0); assert.equal(writes().length, 0); assert.equal(event.start, at(10));
    return { writes: 0, start: event.start };
  });
  await check('confirmed drag sends exactly one guarded update and rerenders the new time', async () => {
    await drag(tile, 44);
    const dialog = page.getByRole('dialog', { name: 'Move “Fixture Dentist”?' });
    await expect(dialog).toBeVisible(); assert.equal(writes().length, 0);
    await dialog.getByRole('button', { name: 'Move', exact: true }).click();
    await expect.poll(() => writes().length).toBe(1); await expect(dialog).toHaveCount(0);
    assert.equal(event.start, at(11)); assert.equal(event.end, at(12));
    await expect.poll(() => tile.evaluate(n => parseFloat(n.style.top))).toBe(11 * 44);
    return { update: writes()[0], start: event.start, end: event.end };
  });
  await check('edge resize retains start and requires host confirmation before one update', async () => {
    await drag(tile.locator('.alm-handle'), 22);
    const dialog = page.getByRole('dialog', { name: 'Change the end of “Fixture Dentist”?' });
    await expect(dialog).toBeVisible(); assert.equal(writes().length, 1);
    await page.screenshot({ path: path.join(evidence, 'resize-confirm.png') });
    await dialog.getByRole('button', { name: 'Change', exact: true }).click();
    await expect.poll(() => writes().length).toBe(2); await expect(dialog).toHaveCount(0);
    assert.equal(event.start, at(11)); assert.equal(event.end, at(12,30));
    assert.deepEqual(Object.keys(writes()[1].body.fields), ['end']);
    await expect.poll(() => tile.evaluate(n => parseFloat(n.style.height))).toBe(64);
    await page.screenshot({ path: path.join(evidence, 'resized.png') });
    return { update: writes()[1], start: event.start, end: event.end };
  });
  await check('reload retains this tab sign-in and renders persisted fake-backend times', async () => {
    await page.reload();
    const nav = page.getByRole('button', { name: 'Calendar', exact: true });
    await expect(nav).toBeVisible({ timeout: 30000 });
    // The shell may reopen Chats. Keep auto-restore as a separate observation.
    const restored = await page.locator('.alm-bar').isVisible();
    console.log('Calendar auto-restore:', restored);
    if (!restored) await nav.click();
    await expect(tile).toBeVisible({ timeout: 30000 });
    await expect.poll(() => tile.evaluate(n => parseFloat(n.style.top))).toBe(11 * 44);
    await expect.poll(() => tile.evaluate(n => parseFloat(n.style.height))).toBe(64);
    assert.equal(writes().length, 2); return { updateCount: 2, autoRestored: restored };
  });
  await check('ordinary session invalidation stops the tab and presents sign-in', async () => {
    await command('sign-out');
    await page.reload();
    await expect(page.getByRole('heading', { name: 'Sign in to Hermes' })).toBeVisible({ timeout: 30000 });
    await expect(page.getByRole('dialog', { name: 'Sign in to Hermes' }).getByText('Run hermes webapp on this computer to sign this browser in.', { exact: true })).toBeVisible();
    await page.screenshot({ path: path.join(evidence, 'sign-in-required.png') });
    return { mechanism: 'actual webapp-sign-out browser credential rotation; not wall-clock TTL expiry' };
  });
  await check('fresh normal launch link recovers after session invalidation without new browser state', async () => {
    const { url } = await command('launch'); await page.goto(url);
    await expect(page.locator('[data-slot="global-nav"]')).toBeVisible({ timeout: 30000 });
    await expect(page.getByRole('heading', { name: 'Sign in to Hermes' })).toHaveCount(0);
    return { sameContext: true, noInjectedCredential: true };
  });
  await check('standard expired-session 401 fixture shows re-sign-in, then a normal launch recovers', async () => {
    await page.route('**/api/webapp/socket-ticket*', route => route.fulfill({ status: 401, contentType: 'application/json', body: JSON.stringify({ error: 'session_expired', detail: 'Synthetic session expired' }) }), { times: 1 });
    await page.reload();
    await expect(page.getByRole('heading', { name: 'Sign in to Hermes' })).toBeVisible({ timeout: 30000 });
    await page.screenshot({ path: path.join(evidence, 'fixture-expired.png') });
    const { url } = await command('launch'); await page.goto(url);
    await expect(page.locator('[data-slot="global-nav"]')).toBeVisible({ timeout: 30000 });
    await expect(page.getByRole('heading', { name: 'Sign in to Hermes' })).toHaveCount(0);
    return { expiry: 'standard request fixture, not a real auth-provider TTL', recovery: 'normal launch link' };
  });
  await check('normal profile selection opens a fixture-work draft and scopes plugin REST to its owner', async () => {
    const select = page.getByRole('button', { name: 'New chat with this agent: fixture-work', exact: true });
    if (!await select.isVisible()) await page.getByRole('button', { name: 'Chats', exact: true }).click();
    await expect(select).toBeVisible({ timeout: 30000 }); await select.click();
    await expect.poll(() => new URL(page.url()).searchParams.get('profile')).toBe('fixture-work');
    const before = calls.length;
    await page.getByRole('button', { name: 'Calendar', exact: true }).click();
    await expect(page.locator('.alm')).toBeVisible();
    await expect.poll(() => calls.slice(before).some(c => c.profile === 'fixture-work')).toBe(true);
    await page.screenshot({ path: path.join(evidence, 'fixture-profile.png') });
    return { profile: 'fixture-work', calendarRequests: calls.slice(before).map(c => ({ path: c.path, profile: c.profile })) };
  });
  fs.writeFileSync(path.join(evidence, 'dom.txt'), await page.locator('body').innerText());
  await check('no page exceptions', async () => { assert.deepEqual(errors, []); return { errors, outsideRequestsBlocked: outside }; });
} catch (e) {
  console.error(String(e)); process.exitCode = 1;
} finally {
  if (page && !page.isClosed()) {
    fs.writeFileSync(path.join(evidence, 'last-dom.txt'), await page.locator('body').innerText().catch(() => 'unavailable'));
    await page.screenshot({ path: path.join(evidence, 'last-state.png') }).catch(() => undefined);
  }
  await browser?.close();
  if (peer.exitCode === null) {
    fs.writeFileSync(path.join(run, 'request.json'), JSON.stringify({ action: 'stop' }));
    await Promise.race([new Promise(resolve => peer.once('exit', resolve)), sleep(15000)]);
    if (peer.exitCode === null) { peer.kill('SIGTERM'); await Promise.race([new Promise(resolve => peer.once('exit', resolve)), sleep(5000)]); }
  }
  results.push({ name: 'owned listener stopped', status: fs.existsSync(path.join(run, 'stopped.json')) && peer.exitCode === 0 ? 'PASS' : 'FAIL', exitCode: peer.exitCode });
  const receipt = { core: CORE, dist: DIST, plugin: path.join(HERE, '..', 'plugin.js'), browser: 'Google Chrome (not WebKit)', results, run };
  fs.writeFileSync(path.join(run, 'results.json'), JSON.stringify(receipt, null, 2));
  console.log('EVIDENCE', run);
}
