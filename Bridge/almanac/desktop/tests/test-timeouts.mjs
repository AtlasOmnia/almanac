// Real exported guard, fake transport at its REST boundary; deterministic deadlines.
import assert from 'node:assert/strict';
const { createWriteGuard, BRIDGE_TIMEOUT_MS } = await import(process.argv[2]);
let passed = 0;
const test = async (name, run) => { await run(); console.log('PASS', name); passed++; };
const key = 'almanac:uncertain-write';
const make = () => {
  const calls = [], values = new Map();
  let response = () => ({});
  const ctx = { storage: { get: k => values.get(k), set: (k, v) => values.set(k, v) },
    rest: async (path, opts) => { calls.push({ path, ...opts }); return response(path, opts); } };
  return { ctx, calls, values, guard: createWriteGuard(ctx), reply: fn => { response = fn; } };
};
const writePaths = ['/cal/events/create', '/cal/events/update', '/cal/events/delete', '/cal/reminders/complete',
  '/cal/attachments/remove', '/cal/attachments/upload?id=E&occurrence=2026-12-14T09%3A00%3A00Z'];
const realNow = Date.now;
let clock = realNow(); Date.now = () => clock;
try {
  for (const path of writePaths) {
    for (const failure of ['504: {"detail":{"code":"timeout","uncertain":true}}', '502: {"detail":{"code":"bad_result"}}', 'Failed to fetch']) {
      await test(`uncertainty fences ${path}: ${failure}`, async () => {
        const t = make(); t.reply(() => { throw new Error(failure); });
        await assert.rejects(t.guard.rest(path, { method: 'POST', timeoutMs: 30000, body: { event: { id: 'E', occurrence: '2026-12-14' } } }), /may or may not/);
        assert.ok(t.guard.state && t.values.get(key));
        assert.ok(t.calls[0].timeoutMs > 30000);
        await assert.rejects(t.guard.rest(path, { method: 'POST' }), /may or may not/);
        assert.equal(t.calls.length, 1);
        t.guard.acknowledge(); assert.ok(t.guard.state);
        await assert.rejects(t.guard.reconcile(async () => {}), /deadline/);
        clock += 180000;
        await assert.rejects(t.guard.reconcile(async () => { throw new Error('read failed'); }), /read failed/);
        t.guard.acknowledge(); assert.ok(t.guard.state);
        t.reply(() => ({}));
        await t.guard.rest('/cal/events?start=a&end=b');
        await t.guard.rest('/cal/templates/apply', { method: 'POST' });
        assert.ok(t.guard.state); // ordinary reads do not clear the fence
        const remount = createWriteGuard(t.ctx);
        await assert.rejects(remount.rest(path, { method: 'POST' }), /may or may not/);
        await t.guard.reconcile(async () => { await t.guard.rest('/cal/events?start=a&end=b'); });
        assert.ok(t.guard.state.reloaded);
        assert.equal(t.calls.filter(c => c.path === path).length, 1);
        t.guard.acknowledge(); assert.equal(t.guard.state, null);
        await t.guard.rest(path, { method: 'POST' });
        assert.equal(t.calls.filter(c => c.path === path).length, 2); // only explicit post-check action
      });
    }
  }
  for (const code of ['changed', 'bad_request', 'no_access', 'not_found', 'read_only', 'busy', 'not_installed', 'unknown_calendar', 'ambiguous_calendar', 'calendar_mismatch']) {
    await test(`definite refusal ${code} does not manufacture uncertainty`, async () => {
      const t = make(); t.reply(() => { throw new Error(`409: {"detail":{"code":"${code}","message":"refused"}}`); });
      await assert.rejects(t.guard.rest('/cal/events/update', { method: 'POST' }), /refused/);
      assert.equal(t.guard.state, null); assert.equal(t.calls.length, 1);
    });
  }
  await test('pending mutation fences reentry and cannot be acknowledged before completion', async () => {
    const t = make(); let finish;
    t.reply(() => new Promise(resolve => { finish = resolve; }));
    const first = t.guard.rest('/cal/events/create', { method: 'POST' });
    await assert.rejects(t.guard.rest('/cal/events/create', { method: 'POST' }), /may or may not/);
    clock += 180000;
    await assert.rejects(t.guard.reconcile(async () => {}), /deadline/);
    t.guard.acknowledge(); assert.ok(t.guard.state);
    finish({ event: { id: 'E' } }); await first;
    assert.equal(t.guard.state, null); assert.equal(t.calls.length, 1);
  });
  await test('read failures remain retryable and uploads keep their longer deadline and reference', async () => {
    const t = make(); t.reply(() => { throw new Error('network'); });
    await assert.rejects(t.guard.rest('/cal/events'));
    assert.equal(t.guard.state, null);
    await assert.rejects(t.guard.rest(writePaths.at(-1), { method: 'POST', timeoutMs: 120000 }));
    assert.equal(t.calls.at(-1).timeoutMs, 120000);
    assert.equal(t.guard.state.event.id, 'E');
    assert.equal(t.guard.state.start, '2026-12-14T09:00:00Z');
    assert.ok(BRIDGE_TIMEOUT_MS > 30000);
  });
} finally { Date.now = realNow; }
assert.equal(passed, 30); // reject empty/partial population
console.log(`${passed} passed, 0 failed`);
