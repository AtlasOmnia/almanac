// Date-only values, all-day days, DST grid positions and zones (DEVELOPMENT.md "Dates and time zones").
// The fake Mac is in New York; run this under several TZ values for the computer showing the panel, e.g.
//   for z in America/New_York America/Los_Angeles Asia/Kolkata Pacific/Auckland; do TZ=$z node --import ./register.mjs test-dates.mjs ./plugin.mjs; done
import { JSDOM } from 'jsdom';
const dom = new JSDOM('<!doctype html><html><body><div id="root"></div></body></html>', { pretendToBeVisual: true });
for (const k of ['window', 'document', 'navigator', 'HTMLElement', 'Node', 'MouseEvent', 'KeyboardEvent', 'Event', 'File', 'Blob', 'FileList', 'getComputedStyle', 'requestAnimationFrame', 'cancelAnimationFrame'])
  if (globalThis[k] === undefined) Object.defineProperty(globalThis, k, { value: dom.window[k], configurable: true, writable: true });
globalThis.IS_REACT_ACT_ENVIRONMENT = true;
const origError = console.error; console.error = (...a) => { if (!String(a[0]).includes('unique "key"')) origError(...a); };

const React = (await import('react')).default;
const { createRoot } = await import('react-dom/client');
const { act } = React;
const mod = await import(process.argv[2]);
const plugin = mod.default;
const LOCAL = Intl.DateTimeFormat().resolvedOptions().timeZone;
const HOUR = 44;

let failures = 0, passes = 0;
const check = (name, ok, detail = '') => { if (ok) { passes++; console.log('PASS', name); } else { failures++; console.log('FAIL', name, detail); } };
const has = name => typeof mod[name] === 'function';
console.log(`# computer zone ${LOCAL}; Mac zone America/New_York`);

// --- the Mac's events (strings as HermesCommand.json writes them in New York)
const base = { calendar: 'Personal', calendarId: 'p', color: '#3b82f6', account: 'iCloud', editable: true, recurring: false, attachments: 0 };
const holiday = { ...base, id: 'AD', occurrence: '2026-11-05T00:00:00-05:00', title: 'Holiday', allDay: true,
  start: '2026-11-05T00:00:00-05:00', end: '2026-11-05T23:59:59-05:00', startDate: '2026-11-05', endDate: '2026-11-05' };
const trip = { ...base, id: 'TR', occurrence: '2026-11-06T00:00:00-05:00', title: 'Trip', allDay: true,
  start: '2026-11-06T00:00:00-05:00', end: '2026-11-08T23:59:59-05:00', startDate: '2026-11-06', endDate: '2026-11-08' };
const standup = { ...base, id: 'FL', occurrence: '2026-11-05T09:00:00-05:00', title: 'Standup', allDay: false,   // floating: no timeZone
  start: '2026-11-05T09:00:00-05:00', end: '2026-11-05T09:30:00-05:00' };
const nyCall = { ...base, id: 'NY', occurrence: '2026-11-05T13:00:00-05:00', title: 'NY call', allDay: false, timeZone: 'America/New_York',
  start: '2026-11-05T13:00:00-05:00', end: '2026-11-05T14:00:00-05:00' };

// DST days of this computer's zone in 2026 (none in e.g. Kolkata).
const dstDays = [];
for (let d = new Date(2026, 0, 1); d.getFullYear() === 2026; d = mod.addDays(d, 1)) {
  const len = (mod.addDays(d, 1) - d) / 3600000;
  if (len !== 24) dstDays.push({ day: new Date(d), hours: len });
}
const isoAt = (d, h) => mod.isoLocal(new Date(d.getFullYear(), d.getMonth(), d.getDate(), h));
const dstEvents = dstDays.map((x, i) => ({ ...base, id: `DST${i}`, occurrence: isoAt(x.day, 10), title: `DST ${i}`, allDay: false, timeZone: LOCAL,
  start: isoAt(x.day, 10), end: isoAt(x.day, 11) }));
const events = [holiday, trip, standup, nyCall, ...dstEvents];

// --- pure helpers (existing exports)
const ag = mod.agendaDays(events, [], new Date(2026, 10, 1), 10);
const daysOf = t => ag.filter(g => g.events.some(e => e.title === t)).map(g => g.day.getDate()).join();
check('list: a New York all-day event is on its own day only', daysOf('Holiday') === '5', daysOf('Holiday'));
check('list: a three-day all-day event covers exactly its days', daysOf('Trip') === '6,7,8', daysOf('Trip'));
check('list: a floating event is on the Mac clock day', daysOf('Standup') === '5', daysOf('Standup'));
const hd = mod.draftFor(holiday);
check('editor: all-day event shows the Mac days', hd.start === '2026-11-05T00:00' && hd.end.slice(0, 10) === '2026-11-05', `${hd.start} ${hd.end}`);
check('editor: unchanged all-day save sends nothing', !Object.keys(mod.fieldsFromDraft(hd)).length, JSON.stringify(mod.fieldsFromDraft(hd)));
check('editor: all-day date change sends dates alone', (() => { const f = mod.fieldsFromDraft({ ...hd, start: '2026-11-06T00:00', end: '2026-11-07T00:00' });
  return f.start === '2026-11-06' && f.end === '2026-11-07' && !('timeZone' in f); })());
const sd = mod.draftFor(standup);
check('editor: floating event shows the Mac clock time', sd.start === '2026-11-05T09:00' && sd.end === '2026-11-05T09:30', `${sd.start} ${sd.end}`);
check('editor: floating edit sends the clock time without offset and stays floating', (() => {
  const f = mod.fieldsFromDraft({ ...sd, start: '2026-11-05T10:00', end: '2026-11-05T10:30' }); return f.start === '2026-11-05T10:00:00' && f.timeZone === null; })());
const nd = mod.draftFor(nyCall);
check('editor: New York event shows New York clock', nd.start === '2026-11-05T13:00', nd.start);
const tpl = mod.draftFromTemplate({ title: 'Off', allDay: true, start: '2026-11-05', end: '2026-11-05' }, 'Personal');
check('template: one-day all-day template stays one day', tpl.start.slice(0, 10) === '2026-11-05' && tpl.end.slice(0, 10) === '2026-11-05', `${tpl.start} ${tpl.end}`);
check('template: its fields send the same day', (() => { const f = mod.fieldsFromDraft(tpl); return f.start === '2026-11-05' && f.end === '2026-11-05'; })());
const nf = mod.fieldsFromDraft(mod.draftFor(null, new Date(2026, 10, 5, 9), 'Personal'));
check('create: a new timed event names its zone explicitly', nf.timeZone === LOCAL && /[+-]\d\d:\d\d$/.test(nf.start), JSON.stringify(nf));
const nfa = mod.fieldsFromDraft({ ...mod.draftFor(null, new Date(2026, 10, 5, 9), 'Personal'), allDay: true });
check('create: a new all-day event sends days and no zone', nfa.start === '2026-11-05' && !('timeZone' in nfa), JSON.stringify(nfa));
const rem = mod.placeReminders([{ id: 'r', title: 'r', due: '2026-11-05', dueHasTime: false }], mod.visibleDays('week', new Date(2026, 10, 5), 7), new Date(2026, 10, 1));
check('reminders: a date-only due is that day', rem.length === 1 && rem[0].day.getDate() === 5 && !rem[0].timed);

// --- new helpers
check('helpers exported', ['allDaySpan', 'evStart', 'evEnd', 'onDay', 'minuteOfDay', 'atMinute', 'movedTimes', 'resizedEnd', 'wireTime', 'withStart'].every(has));
if (['allDaySpan', 'minuteOfDay', 'atMinute', 'movedTimes', 'wireTime', 'withStart', 'evStart'].every(has)) {
  check('allDaySpan: Mac dates, inclusive; old bridges without endDate', (() => {
    const a = mod.allDaySpan(trip), b = mod.allDaySpan({ allDay: true, start: '2026-11-06T00:00:00-05:00', end: '2026-11-08T23:59:59-05:00' });
    const c = mod.allDaySpan({ allDay: true, start: '2026-11-06T00:00:00-05:00', end: '2026-11-09T00:00:00-05:00' });   // exclusive midnight
    return [a, b, c].every(s => s.first.getDate() === 6 && s.last.getDate() === 8);
  })());
  for (const { day, hours } of dstDays) {
    const ten = new Date(day.getFullYear(), day.getMonth(), day.getDate(), 10);
    check(`minuteOfDay: 10:00 on the ${hours}-hour day ${mod.isoLocal(day).slice(0, 10)} is minute 600`, mod.minuteOfDay(ten, day) === 600, mod.minuteOfDay(ten, day));
    check(`atMinute: minute 600 on ${mod.isoLocal(day).slice(0, 10)} is 10:00`, mod.atMinute(day, 600).getHours() === 10 && mod.atMinute(day, 600).getMinutes() === 0);
  }
  const mv = mod.movedTimes(standup, 1, 60);
  check('drag: floating event moves by Mac clock and writes it without offset', mod.wireTime(standup, mv.start) === '2026-11-06T10:00:00' && mod.wireTime(standup, mv.end) === '2026-11-06T10:30:00',
    `${mod.wireTime(standup, mv.start)} ${mod.wireTime(standup, mv.end)}`);
  const mz = mod.movedTimes(nyCall, 0, 30);
  check('drag: zoned event writes an exact time', mod.wireTime(nyCall, mz.start) === mod.isoLocal(new Date('2026-11-05T13:30:00-05:00')));
  const ws = mod.withStart({ allDay: true, start: '2026-11-06T00:00', end: '2026-11-07T00:00' }, '2026-03-07');
  const ws2 = mod.withStart({ allDay: true, start: '2026-03-07T00:00', end: '2026-03-09T00:00' }, '2026-10-31');
  check('editor: moving an all-day start keeps its number of days across DST', ws.end === '2026-03-08T00:00' && ws2.end === '2026-11-02T00:00', `${ws.end} ${ws2.end}`);
}

// --- rendered panel against the fake Mac
const calls = [];
const ctx = {
  storage: { _m: {}, get(k) { return this._m[k]; }, set(k, v) { this._m[k] = v; } },
  registered: [], register(x) { this.registered.push(x); },
  async rest(path, opts = {}) {
    calls.push({ path, ...opts });
    const [p] = path.split('?');
    if (p === '/cal/status') return { ok: true, calendarAccess: true, reminderAccess: false };
    if (p === '/cal/calendars') return { calendars: [{ id: 'p', title: 'Personal', account: 'iCloud', writable: true, color: '#3b82f6' }], default: 'Personal' };
    if (p === '/cal/events') return { events };
    if (p === '/cal/event') { const id = new URLSearchParams(path.split('?')[1]).get('id'); return { event: events.find(e => e.id === id) }; }
    if (p === '/cal/templates') return { templates: [{ name: 'Day off', title: 'Day off', durationMinutes: 1440, allDay: true }] };
    if (p === '/cal/templates/apply') return { template: 'Day off', fields: { title: 'Day off', allDay: true, start: '2026-11-05', end: '2026-11-05' } };
    if (p === '/cal/events/create' || p === '/cal/events/update') return { event: null };
    return {};
  },
};
plugin.register(ctx);
const root = createRoot(document.getElementById('root'));
const flush = async (n = 6) => { for (let i = 0; i < n; i++) await act(async () => { await new Promise(r => setTimeout(r, 5)); }); };
const $ = s => document.querySelector(s), $$ = s => [...document.querySelectorAll(s)];
const button = name => $$('button').find(b => b.textContent === name);
const click = async el => { await act(async () => { el.click(); }); await flush(); };
await act(async () => root.render(ctx.registered.find(r => r.area === 'routes').render())); await flush();

async function openMonth(y, m) {
  await click($$('.alm-bar button').find(b => b.textContent === 'Today'));
  await click($$('.alm-seg button').find(b => b.textContent === 'Month'));
  const now = new Date(), diff = (y - now.getFullYear()) * 12 + (m - now.getMonth());
  for (let i = 0; i < Math.abs(diff); i++) await click($(`.alm-bar button[aria-label="${diff > 0 ? 'Next' : 'Previous'}"]`));
}
async function openDay(d) {
  await openMonth(d.getFullYear(), d.getMonth());
  const cell = $$('.alm-mcell').find(c => !c.classList.contains('out') && c.querySelector('.alm-mnum')?.textContent === String(d.getDate()));
  await click(cell.querySelector('.alm-mnum'));
}

await openMonth(2026, 10);
const cellsWith = t => $$('.alm-mcell').filter(c => [...c.querySelectorAll('.alm-chip')].some(x => x.textContent.includes(t)));
check('month: the all-day Holiday is in exactly one cell, Nov 5', cellsWith('Holiday').length === 1 && cellsWith('Holiday')[0].querySelector('.alm-mnum').textContent === '5',
  cellsWith('Holiday').map(c => c.querySelector('.alm-mnum').textContent).join());
check('month: the Trip is in exactly Nov 6–8', cellsWith('Trip').map(c => c.querySelector('.alm-mnum').textContent).join() === '6,7,8',
  cellsWith('Trip').map(c => c.querySelector('.alm-mnum').textContent).join());
await click(cellsWith('Trip')[0].querySelector('.alm-chip'));
const when = $('.alm-side .alm-row')?.textContent || '';
check('details: a multi-day all-day event names its first and last day', when.includes(new Date(2026, 10, 6).toLocaleDateString([], { weekday: 'short', month: 'short', day: 'numeric' }))
  && when.includes(new Date(2026, 10, 8).toLocaleDateString([], { weekday: 'short', month: 'short', day: 'numeric' })) && when.includes('all day'), when);
await click($('.alm-side button[aria-label="Close details"]'));

await openDay(new Date(2026, 10, 5));
check('day view: Holiday in the all-day row', $$('.alm-allday .alm-chip').some(c => c.textContent === 'Holiday'));
const top = t => parseFloat($$('.alm-ev').find(n => n.textContent.includes(t))?.style.top);
check('day view: floating Standup sits at the 9:00 line', top('Standup') === 9 * HOUR, top('Standup'));
const callTop = (new Date('2026-11-05T13:00:00-05:00').getHours() * 60 + new Date('2026-11-05T13:00:00-05:00').getMinutes()) / 60 * HOUR;
check('day view: New York 1 PM sits at its local clock line', !$$('.alm-ev').some(n => n.textContent.includes('NY call')) || top('NY call') === callTop, `${top('NY call')} vs ${callTop}`);

// drag the floating event down an hour: writes the Mac clock time, no offset
const fire = (node, type, init) => node.dispatchEvent(new window.MouseEvent(type, { bubbles: true, cancelable: true, button: 0, ...init }));
const su = $$('.alm-ev').find(n => n.textContent.includes('Standup'));
await act(async () => { fire(su, 'pointerdown', { clientX: 5, clientY: 100 }); fire(su, 'pointermove', { clientX: 5, clientY: 144 }); fire(su, 'pointerup', { clientX: 5, clientY: 144 }); });
await flush(2);
calls.length = 0;
if ($('.confirm-ok')) await click($('.confirm-ok'));
const mvBody = calls.find(c => c.path === '/cal/events/update')?.body;
check('drag: floating move sends 10:00 Mac clock without offset', mvBody?.fields.start === '2026-11-05T10:00:00' && mvBody.fields.end === '2026-11-05T10:30:00'
  && mvBody.expect.start === standup.start, JSON.stringify(mvBody));

for (const [i, { day, hours }] of dstDays.entries()) {
  await openDay(day);
  check(`day view: 10:00 on the ${hours}-hour DST day ${mod.isoLocal(day).slice(0, 10)} sits at the 10:00 line`, top(`DST ${i}`) === 10 * HOUR, top(`DST ${i}`));
}
if (!dstDays.length) console.log(`SKIP no DST in ${LOCAL} during 2026`);

// new event: explicit zone on create
calls.length = 0;
await click(button('New event'));
const titleBox = $('.dialog input');
await act(async () => { Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value').set.call(titleBox, 'Zoned');
  titleBox.dispatchEvent(new window.Event('input', { bubbles: true })); }); await flush(2);
await click(button('Add event'));
const cr = calls.find(c => c.path === '/cal/events/create')?.body?.fields;
check('create from the panel sends this computer\'s zone', cr && cr.timeZone === LOCAL && /[+-]\d\d:\d\d$/.test(cr.start), JSON.stringify(cr));

// all-day template: one day in the editor and in the request
const tsel = $('select[aria-label="New from template"]');
await act(async () => { tsel.value = 'Day off'; tsel.dispatchEvent(new window.Event('change', { bubbles: true })); }); await flush();
const dates = $$('.dialog input[type=date]').map(i => i.value);
check('template editor shows Nov 5 – Nov 5', dates.join() === '2026-11-05,2026-11-05', dates.join());
calls.length = 0;
await click(button('Add event'));
const ct = calls.find(c => c.path === '/cal/events/create')?.body?.fields;
check('template create sends one day', ct && ct.allDay === true && ct.start === '2026-11-05' && ct.end === '2026-11-05' && !('timeZone' in ct), JSON.stringify(ct));

await act(async () => root.unmount());
console.log(`\n${passes} passed, ${failures} failed`);
process.exit(failures ? 1 : 0);
