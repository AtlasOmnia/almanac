// Renders the Almanac panel in jsdom against a fake Mac backend and exercises the main flows.
import { JSDOM } from 'jsdom';
const dom = new JSDOM('<!doctype html><html><body><div id="root"></div></body></html>', { pretendToBeVisual: true });
for (const k of ['window', 'document', 'navigator', 'HTMLElement', 'Node', 'MouseEvent', 'KeyboardEvent', 'Event', 'File', 'Blob', 'FileList', 'getComputedStyle', 'requestAnimationFrame', 'cancelAnimationFrame'])
  if (globalThis[k] === undefined) Object.defineProperty(globalThis, k, { value: dom.window[k], configurable: true, writable: true });
globalThis.IS_REACT_ACT_ENVIRONMENT = true;
dom.window.URL.createObjectURL = () => 'blob:x'; dom.window.URL.revokeObjectURL = () => {};

const React = (await import('react')).default;
const { createRoot } = await import('react-dom/client');
const { act } = React;
const plugin = (await import(process.argv[2])).default;
const mod = await import(process.argv[2]);

let failures = 0, passes = 0;
const check = (name, ok, detail = '') => { if (ok) { passes++; console.log('PASS', name); } else { failures++; console.log('FAIL', name, detail); } };

// --- pure helpers
check('clampDays 0→1, 20→14, "5"→5', mod.clampDays(0) === 1 && mod.clampDays(20) === 14 && mod.clampDays('5') === 5);
check('visibleDays days view = N from anchor', mod.visibleDays('days', new Date(2026, 9, 29, 15), 14).length === 14 && mod.visibleDays('days', new Date(2026, 9, 29, 15), 14)[0].getDate() === 29);
check('visibleDays week starts Sunday', mod.visibleDays('week', new Date(2026, 9, 29), 3)[0].getDay() === 0);
check('month grid 42 cells', mod.visibleDays('month', new Date(2026, 9, 15), 3).length === 42);
check('stepAnchor days moves N', mod.stepAnchor('days', new Date(2026, 9, 29), 10, 1).getDate() === 8);
check('snap 37→30, 52→45', mod.snapMinutes(37) === 30 && mod.snapMinutes(52) === 45);
check('isoLocal has offset', /T10:30:00[+-]\d\d:\d\d$/.test(mod.isoLocal(new Date(2026, 9, 29, 10, 30))));
const lay = mod.layoutColumns([{ start: 600, end: 660 }, { start: 630, end: 660 }, { start: 700, end: 720 }]);
check('layout overlap two columns', lay[0].count === 2 && lay[1].count === 2 && lay[0].column !== lay[1].column && lay[2].count === 1);
const now = new Date(2026, 9, 29, 12);
const days = mod.visibleDays('week', now, 7);
const placed = mod.placeReminders([{ id: 'a', title: 'late', due: '2026-10-20' }, { id: 'b', title: 'timed', due: mod.isoLocal(new Date(2026, 9, 30, 17)), dueHasTime: true }, { id: 'c', title: 'none' }], days, now);
check('reminders: overdue→today all-day, timed→grid, undated hidden', placed.length === 2 && placed.find(p => p.r.id === 'a').overdue && mod.sameDay(placed.find(p => p.r.id === 'a').day, now)
  && placed.find(p => p.r.id === 'b').timed && placed.find(p => p.r.id === 'b').minute === 1020);
check('errorText reads detail.message', mod.errorText(new Error('409: {"detail":{"code":"changed","message":"It changed."}}')) === 'It changed.');
check('fieldsFromDraft: new all-day uses dates; alert none dropped', (() => { const f = mod.fieldsFromDraft({ original: null, title: ' X ', allDay: true, start: '2026-10-30T00:00', end: '2026-10-30T00:00', location: '', notes: '', calendar: 'Work', alert: 'none', recurrence: 'weekly' });
  return f.title === 'X' && f.start === '2026-10-30' && f.recurrence === 'weekly' && !('alertMinutes' in f) && f.calendar === 'Work'; })());
check('fieldsFromDraft: edit with alert none removes alerts', mod.fieldsFromDraft({ original: { id: 1 }, title: 'X', allDay: false, start: '2026-10-30T10:00', end: '2026-10-30T11:00', location: '', notes: '', calendar: '', alert: 'none' }).alertMinutes === -1);

// --- fake Mac backend
const today = new Date(); today.setHours(0, 0, 0, 0);
const at = (h, m = 0, d = 0) => { const x = new Date(today); x.setDate(x.getDate() + d); x.setHours(h, m, 0, 0); return mod.isoLocal(x); };
let events = [
  { id: 'E1', occurrence: at(10), title: 'Dentist', start: at(10), end: at(11), allDay: false, calendar: 'Personal', calendarId: 'p', color: '#3b82f6', account: 'iCloud', editable: true, recurring: false, attachments: 1 },
  { id: 'E2', occurrence: at(13), title: 'Board meeting', start: at(13), end: at(14), allDay: false, calendar: 'Work', calendarId: 'w', color: '#ef4444', account: 'Exchange', editable: true, recurring: true, attachments: 0 },
  { id: 'E4', occurrence: at(19), title: 'Tokyo sync', start: at(19), end: at(19, 45), allDay: false, calendar: 'Work', calendarId: 'w', color: '#ef4444', account: 'Exchange', editable: false, recurring: false, attachments: 0, timeZone: 'Asia/Tokyo' },
  { id: 'E5', occurrence: at(16), title: 'Site visit', start: at(16), end: at(17), allDay: false, calendar: 'Work', calendarId: 'w', color: '#ef4444', account: 'Exchange', editable: false, recurring: false, attachments: 0, location: 'Exampleton General Hospital' },
  { id: 'E6', occurrence: at(8), title: 'Client breakfast', start: at(8), end: at(8, 45), allDay: false, calendar: 'Work', calendarId: 'w', color: '#ef4444', account: 'Exchange', editable: false, recurring: false, attachments: 0, location: 'Columbia Restaurant' },
  { id: 'E3', occurrence: at(0), title: 'Holiday', start: at(0), end: at(23, 59), allDay: true, calendar: 'Holidays', calendarId: 'h', color: '#22c55e', account: 'Subscribed', editable: false, recurring: false, attachments: 0 },
];
let detailNote = 'Bring forms', delayDetail, failUpdate = null, detailExtra = {};
const DIGEST = 'ab'.repeat(32);
let travelResp;
const calls = [];
let statusResp = { ok: true, calendarAccess: true, reminderAccess: true };
let calendarsResp = { calendars: [{ id: 'p', title: 'Personal', account: 'iCloud', writable: true, color: '#3b82f6' }, { id: 'w', title: 'Work', account: 'Exchange', writable: true, color: '#ef4444' },
  { id: 'h', title: 'Holidays', account: 'Subscribed', writable: false, color: '#22c55e' }], default: 'Personal' };
let templateFields = { title: 'Gym', start: at(18, 0, 1), end: at(19, 0, 1), location: 'Equinox', alertMinutes: 30 };
let createHook = null;
const ctx = {
  storage: { _m: {}, get(k) { return this._m[k]; }, set(k, v) { this._m[k] = v; } },
  registered: [],
  register(x) { this.registered.push(x); },
  async rest(path, opts = {}) {
    calls.push({ path, ...opts });
    const [p] = path.split('?');
    if (p === '/cal/status') return statusResp;
    if (p === '/cal/calendars') return calendarsResp;
    if (p === '/cal/events') return { events };
    if (p === '/cal/event') { if (delayDetail) return delayDetail; const id = new URLSearchParams(path.split('?')[1]).get('id'); return { event: { ...events.find(e => e.id === id), notes: detailNote, notesDigest: DIGEST, ...detailExtra } }; }
    if (p === '/cal/reminders') return { reminders: [{ id: 'R1', title: 'Pay rent', due: at(9), dueHasTime: true, list: 'Home', color: '#f59e0b' }, { id: 'R2', title: 'Renew passport', due: '2020-01-01', dueHasTime: false, list: 'Home' }] };
    if (p === '/cal/search') { const qq = new URLSearchParams(path.split('?')[1]).get('query').toLowerCase(); const hits = events.filter(e => e.title.toLowerCase().includes(qq)); return { upcoming: hits, past: [], totalUpcoming: hits.length, totalPast: 0 }; }
    if (p === '/cal/templates') return { templates: [{ name: 'Gym', title: 'Gym', durationMinutes: 60 }] };
    if (p === '/cal/templates/apply') return { template: 'Gym', fields: templateFields };
    if (p === '/cal/events/create' && createHook) return createHook(opts.body);
    if (p === '/cal/travel') return typeof travelResp === 'function' ? travelResp(new URLSearchParams(path.split('?')[1])) : travelResp;
    if (p === '/cal/attachments') return { attachments: [{ id: 'A1', fileName: 'forms.pdf', bytes: 2048 }] };
    if (p === '/cal/attachments/download') return { fileName: 'forms.pdf', contentType: 'application/pdf', base64: btoa('pdf') };
    if (p === '/cal/events/update' && failUpdate) throw failUpdate;
    if (p === '/cal/events/delete' && failUpdate) throw failUpdate;
    if (p === '/cal/events/update') { const b = opts.body; const e = events.find(x => x.id === b.event.id); Object.assign(e, b.fields.start ? { start: b.fields.start } : {}, b.fields.end ? { end: b.fields.end } : {}); return { event: e }; }
    return {};
  },
};
plugin.register(ctx);
check('registers /calendar route and sidebar entry', ctx.registered.some(r => r.data?.path === '/calendar' && r.area === 'routes') && ctx.registered.some(r => r.area === 'nav' && r.data.label === 'Calendar'));

const root = createRoot(document.getElementById('root'));
const page = ctx.registered.find(r => r.area === 'routes');
const flush = async (n = 6) => { for (let i = 0; i < n; i++) await act(async () => { await new Promise(r => setTimeout(r, 5)); }); };
await act(async () => root.render(page.render()));
await flush();
const $ = s => document.querySelector(s), $$ = s => [...document.querySelectorAll(s)];
const text = () => document.body.textContent;
check('week view shows events', text().includes('Dentist') && text().includes('Board meeting') && text().includes('Holiday'));
check('7 day headers in week', $$('.alm-dayhead').length === 7);
check('reminders: timed chip + overdue chip on today', text().includes('Pay rent') && text().includes('Renew passport') && text().includes('overdue'));
check('read-only event has no handle; editable ones do', $$('.alm-handle').length === 2);

// ---- sidebar: calendars, mini month, pop-out
check('groupCalendars by account, Other last', (() => { const g = mod.groupCalendars([{ id: 1, account: 'b' }, { id: 2 }, { id: 3, account: 'a' }, { id: 4, account: 'b' }]);
  return g.map(x => x.account).join() === 'a,b,Other' && g[1].calendars.length === 2; })());
check('visibleEvents drops hidden calendars only', mod.visibleEvents([{ calendarId: 'a' }, { calendarId: 'b' }], ['a']).length === 1 && mod.visibleEvents([{ calendarId: 'a' }], []).length === 1);
check('miniMonthDays: 42 days from the Sunday on or before the 1st', (() => { const d = mod.miniMonthDays(new Date(2026, 10, 15)); return d.length === 42 && d[0].getDay() === 0 && d[0] <= new Date(2026, 10, 1) && mod.addDays(d[0], 7) > new Date(2026, 10, 1); })());
check('sidebar open by default with accounts and calendars', $('.alm-nav') && [...$$('.alm-nav .alm-acct span')].map(n => n.textContent).join('|') === 'Calendars|Exchange|iCloud|Subscribed|Reminders' && $$('.alm-nav .alm-cal').length === 4);
check('read-only calendar shows a lock', $$('.alm-nav .alm-cal').find(n => n.textContent.includes('Holidays'))?.querySelector('.lock'));
const workBox = $('.alm-nav input[aria-label="Work"]');
await act(async () => { workBox.click(); }); await flush();
check('unticking Work hides its events and is remembered', !$('.alm-main').textContent.includes('Board meeting') && $('.alm-main').textContent.includes('Dentist') && JSON.stringify(ctx.storage._m['almanac:hidden']) === '["w"]');
check('"Show all" appears once something is hidden', [...$$('.alm-nav .alm-acct button')].some(b => b.textContent === 'Show all'));
const exchHide = [...$$('.alm-nav .alm-acct')].find(n => n.textContent.startsWith('Exchange')).querySelector('button');
check('account button offers Show all when its calendars are hidden', exchHide.textContent === 'Show all');
await act(async () => { exchHide.click(); }); await flush();
check('account Show all brings Work back', text().includes('Board meeting') && ctx.storage._m['almanac:hidden'].length === 0);
const subsHide = [...$$('.alm-nav .alm-acct')].find(n => n.textContent.startsWith('Subscribed')).querySelector('button');
await act(async () => { subsHide.click(); }); await flush();
check('account Hide all hides its calendars', !$('.alm-main').textContent.includes('Holiday') && ctx.storage._m['almanac:hidden'].includes('h'));
await act(async () => { [...$$('.alm-nav .alm-acct button')].find(b => b.textContent === 'Show all').click(); }); await flush();
check('top Show all shows everything', $('.alm-main').textContent.includes('Holiday') && ctx.storage._m['almanac:hidden'].length === 0);
const remBox = $('.alm-nav input[aria-label="Show reminders"]');
await act(async () => { remBox.click(); }); await flush();
check('Show reminders off hides reminder chips', !text().includes('Pay rent') && ctx.storage._m['almanac:reminders'] === false);
await act(async () => { $('.alm-nav input[aria-label="Show reminders"]').click(); }); await flush();
check('Show reminders back on', text().includes('Pay rent'));
calls.length = 0;
const nextWeekDay = mod.addDays(new Date(), 7);
const miniBtn = $$('.alm-mini button').find(b => b.getAttribute('aria-label') === nextWeekDay.toLocaleDateString([], { weekday: 'long', month: 'long', day: 'numeric', year: 'numeric' }));
if (miniBtn) { await act(async () => { miniBtn.click(); }); await flush(); }
const evNext = calls.filter(c => c.path.startsWith('/cal/events?')).pop();
check('mini month jumps the week to the picked day', miniBtn && evNext && new Date(new URLSearchParams(evNext.path.split('?')[1]).get('start')) <= nextWeekDay
  && new Date(new URLSearchParams(evNext.path.split('?')[1]).get('end')) > nextWeekDay, evNext?.path);
await act(async () => { [...$$('.alm-bar button')].find(b => b.textContent === 'Today').click(); }); await flush();
const sideBtn = $('.alm-bar button[aria-label="Hide calendars"]');
await act(async () => { sideBtn.click(); }); await flush(2);
check('toolbar button hides the sidebar and remembers it', !$('.alm-nav') && ctx.storage._m['almanac:sidebar'] === false && $('.alm-bar button[aria-label="Show calendars"]'));
await act(async () => { $('.alm-bar button[aria-label="Show calendars"]').click(); }); await flush(2);
check('and shows it again', $('.alm-nav') && ctx.storage._m['almanac:sidebar'] === true);

const fire = (node, type, init) => node.dispatchEvent(new window.MouseEvent(type, { bubbles: true, cancelable: true, button: 0, ...init }));
// drag move +1h
const dentist = $$('.alm-ev').find(n => n.textContent.includes('Dentist'));
await act(async () => { fire(dentist, 'pointerdown', { clientX: 100, clientY: 100 }); fire(dentist, 'pointermove', { clientX: 100, clientY: 144 }); fire(dentist, 'pointerup', { clientX: 100, clientY: 144 }); }); // all in one batch: fast drag
await flush(2);
check('drag asks to confirm a move', $('.confirm') && $('.confirm').textContent.includes('Move “Dentist”'));
calls.length = 0;
await act(async () => { $('.confirm-ok').click(); }); await flush();
const upd = calls.find(c => c.path === '/cal/events/update');
check('confirmed move sends start/end +60 min with expect snapshot', upd && new Date(upd.body.fields.start).getHours() === 11 && new Date(upd.body.fields.end).getHours() === 12
  && upd.body.expect.title === 'Dentist' && upd.body.expect.start === at(10), JSON.stringify(upd?.body));

// resize +30 via handle
const board = $$('.alm-ev').find(n => n.textContent.includes('Board meeting'));
const handle = board.querySelector('.alm-handle');
await act(async () => { fire(handle, 'pointerdown', { clientX: 10, clientY: 200 }); }); await act(async () => { fire(handle, 'pointermove', { clientX: 10, clientY: 222 }); }); await act(async () => { fire(handle, 'pointerup', { clientX: 10, clientY: 222 }); }); // slow drag
await flush(2);
check('handle drag asks to change the end (this occurrence)', $('.confirm')?.textContent.includes('Change the end of “Board meeting”') && $('.confirm').textContent.includes('this occurrence only'));
calls.length = 0;
await act(async () => { $('.confirm-ok').click(); }); await flush();
const rs = calls.find(c => c.path === '/cal/events/update');
check('resize sends only end +30 min', rs && !rs.body.fields.start && new Date(rs.body.fields.end).getMinutes() === 30 && new Date(rs.body.fields.end).getHours() === 14, JSON.stringify(rs?.body));

// escape cancels
const d2 = $$('.alm-ev').find(n => n.textContent.includes('Dentist'));
await act(async () => { fire(d2, 'pointerdown', { clientX: 0, clientY: 0 }); fire(d2, 'pointermove', { clientX: 0, clientY: 88 }); });
await act(async () => { window.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape' })); });
await act(async () => { fire(d2, 'pointerup', { clientX: 0, clientY: 88 }); }); await flush(2);
check('Escape cancels a drag (no confirm, details open instead)', !$('.confirm'));

// click → details with attachments
const d3 = $$('.alm-ev').find(n => n.textContent.includes('Dentist'));
await act(async () => { fire(d3, 'pointerdown', { clientX: 5, clientY: 5 }); fire(d3, 'pointerup', { clientX: 5, clientY: 5 }); }); await flush();
check('click opens details with notes and attachment', $('.alm-side') && text().includes('Bring forms') && text().includes('forms.pdf'));
// upload via input
calls.length = 0;
const input = $('.alm-side input[type=file]');
const file = new window.File(['hello'], 'agenda.txt', { type: 'text/plain' });
if (!file.arrayBuffer) file.arrayBuffer = async () => new TextEncoder().encode('hello').buffer;
Object.defineProperty(input, 'files', { value: [file], configurable: true });
await act(async () => { input.dispatchEvent(new window.Event('change', { bubbles: true })); }); await flush();
const up = calls.find(c => c.path.startsWith('/cal/attachments/upload'));
check('Add File uploads via multipart with event ref', up && up.upload?.filename === 'agenda.txt' && up.path.includes('id=E1') && up.method === 'POST', JSON.stringify(up && { ...up, upload: up.upload?.filename }));
// remove attachment asks
const trash = [...document.querySelectorAll('.alm-file button')].find(b => b.title === 'Remove');
await act(async () => { trash.click(); }); await flush(2);
check('removing a file asks first', $('.confirm')?.textContent.includes('Remove forms.pdf?'));
calls.length = 0;
await act(async () => { $('.confirm-ok').click(); }); await flush();
check('confirmed remove calls the Mac', calls.some(c => c.path === '/cal/attachments/remove' && c.body.attachmentId === 'A1'));
// delete asks
const del = [...document.querySelectorAll('.alm-side button')].find(b => b.textContent === 'Delete');
await act(async () => { del.click(); }); await flush(2);
check('delete asks first and mentions kept files', $('.confirm')?.textContent.includes('Delete “Dentist”'));
await act(async () => { $('.confirm-cancel').click(); }); await flush(2);
check('cancel sends nothing', !calls.some(c => c.path === '/cal/events/delete'));
// edit opens editor and saves
const edit = [...document.querySelectorAll('.alm-side button')].find(b => b.textContent === 'Edit');
await act(async () => { edit.click(); }); await flush(2);
check('editor opens with title', $('.dialog') && $('.dialog input').value === 'Dentist');
calls.length = 0;
const saveBtn = [...document.querySelectorAll('.dialog button')].find(b => b.textContent === 'Save changes');
await act(async () => { saveBtn.click(); }); await flush();
const updates = () => calls.filter(c => c.path === '/cal/events/update');
check('unchanged save closes without a write', !$('.dialog') && !updates().length);
const clickEvent = async name => {
  const el = $$('.alm-ev').find(n => n.textContent.includes(name));
  await act(async () => { for (const type of ['pointerdown','pointerup']) fire(el, type, { clientX: 5, clientY: 5 }); }); await flush();
};
const button = name => $$('button').find(b => b.textContent === name);
let release;
delayDetail = new Promise(resolve => { release = resolve; });
await clickEvent('Board meeting');
check('summary cannot be edited while loading', !button('Edit') || button('Edit').disabled);
delayDetail = null;
detailNote = 'x'.repeat(2000); // Mac returns only this prefix for a longer note.
await clickEvent('Dentist');
await act(async () => release({ event: events[1] })); await flush();
check('late detail cannot replace selection', $('.alm-side').textContent.includes('Dentist'));
await clickEvent('Dentist');
await act(async () => button('Edit').click());
check('possibly incomplete notes are read-only', $('.dialog textarea').readOnly);
await act(async () => {
  const input = $('.dialog input');
  Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value').set.call(input, 'Checkup');
  input.dispatchEvent(new window.Event('input', { bubbles: true }));
});
await act(async () => button('Save changes').click()); await flush();
const sv = updates().at(-1)?.body;
check('rename sends only title and keeps original expectations', sv?.expect.title === 'Dentist' && sv.scope === 'occurrence' && JSON.stringify(sv.fields) === '{"title":"Checkup"}', Object.keys(sv?.fields || {}));
detailNote = 'Bring forms';
const draft = mod.draftFor({ ...events[0], notes: detailNote, location: 'A', timeZone: 'Asia/Tokyo' });
check('intentional clear is not omitted', JSON.stringify(mod.fieldsFromDraft({ ...draft, notes: '' })) === '{"notes":""}');
check('reverted zone sends nothing', !Object.keys(mod.fieldsFromDraft({ ...draft, zoneChanged: true })).length);
const capped = mod.draftFor({ ...events[0], notes: 'a'.repeat(2000) });
check('a preview cannot be cleared even if the form changes', !('notes' in mod.fieldsFromDraft({ ...capped, notes: '' })));
const longNote = 'a'.repeat(9999) + 'Z';
check('new note retains its last character at the write limit', mod.fieldsFromDraft({ ...draft, notes: longNote }).notes === longNote);
let tooLong = false;
try { mod.fieldsFromDraft({ ...draft, notes: longNote + '!' }); } catch (e) { tooLong = e.message.includes('10,000'); }
check('oversize note blocked before silent truncation', tooLong);
delayDetail = Promise.resolve({ event: events[1] });
await clickEvent('Dentist');
check('wrong event details disable editing and explain retry', button('Edit')?.disabled && text().includes('retry'));
delayDetail = null;
await clickEvent('Dentist');
check('reselect after error enables editing', button('Edit')?.disabled === false);

// ---- conflicts: exact snapshot of overwritten fields, warning, draft kept, no retry
const detailed = { ...events[0], notes: 'Bring forms', notesDigest: DIGEST, location: 'Main St', alertMinutes: [15], url: 'https://x' };
const listRow = { ...events[0] };   // a grid/list event: no details
check('expectOf for a move is title/start/end only', JSON.stringify(Object.keys(mod.expectOf(listRow, { start: 'a', end: 'b' }))) === '["title","start","end"]');
check('expectOf protects each overwritten field, calendar by id', (() => { const x = mod.expectOf(detailed, { location: 'Elm', notes: 'n', calendar: 'Work', alertMinutes: -1, title: 'T' });
  return x.location === 'Main St' && x.notesDigest === DIGEST && x.calendarId === 'p' && JSON.stringify(x.alertMinutes) === '[15]' && !('notes' in x) && !('calendar' in x); })());
check('expectOf sends null for a cleared location', mod.expectOf({ ...detailed, location: undefined }, { location: 'Elm' }).location === null);
let unprotected = '';
try { mod.expectOf(listRow, { notes: 'n' }); } catch (e) { unprotected = e.message; }
check('a notes edit without loaded details is refused, not sent unprotected', unprotected.includes('Nothing was saved'), unprotected);
check('a delete sends everything it knows', (() => { const a = mod.expectOf(detailed, null), b = mod.expectOf(listRow, null);
  return a.notesDigest === DIGEST && a.url === 'https://x' && a.calendarId === 'p' && a.allDay === false && !('notesDigest' in b) && !('alertMinutes' in b) && b.calendarId === 'p'; })());
check('errorCode reads detail.code', mod.errorCode(new Error('409: {"detail":{"code":"changed","message":"x"}}')) === 'changed' && mod.errorCode(new Error('boom')) === '');
const CONFLICT = 'This event was changed elsewhere after it was reviewed (title, notes). Nothing was changed. Reload it to see the latest version, then make the edit again.';
failUpdate = new Error(`409: ${JSON.stringify({ detail: { code: 'changed', message: CONFLICT } })}`);
await clickEvent('Dentist');
await act(async () => button('Edit').click());
const setField = (el, v) => { const proto = Object.getPrototypeOf(el); Object.getOwnPropertyDescriptor(proto, 'value').set.call(el, v); el.dispatchEvent(new window.Event('input', { bubbles: true })); };
await act(async () => { setField($('.dialog input'), 'Checkup with Dr. Lee'); setField($('.dialog textarea'), 'Bring forms and insurance card'); });
calls.length = 0;
await act(async () => button('Save changes').click()); await flush();
const tried = updates();
check('save sends the notes fingerprint, not the preview text', tried.length === 1 && tried[0].body.expect.notesDigest === DIGEST && !('notes' in tried[0].body.expect)
  && tried[0].body.fields.notes === 'Bring forms and insurance card', JSON.stringify(tried[0]?.body));
check('conflict is warned in the editor', $('[data-testid=conflict]')?.textContent.includes('Changed on another device') && $('[data-testid=conflict]').textContent.includes('(title, notes)'));
check('draft is preserved after a conflict', $('.dialog') && $('.dialog input').value === 'Checkup with Dr. Lee' && $('.dialog textarea').value === 'Bring forms and insurance card');
check('no automatic retry, latest reloaded behind the draft', updates().length === 1 && calls.some(c => c.path.startsWith('/cal/events?')));
check('save is usable again (user decides)', button('Save changes') && !button('Save changes').disabled);
await act(async () => button('Cancel').click()); await flush(2);
failUpdate = null;
detailExtra = { notesTruncated: true };
detailNote = 'é'.repeat(1990);   // a flagged preview shorter than 2,000 UTF-16 units
await clickEvent('Dentist');
await act(async () => button('Edit').click());
check('flagged truncated notes are read-only', $('.dialog textarea').readOnly);
await act(async () => button('Cancel').click()); await flush(2);
detailExtra = {}; detailNote = 'Bring forms';
failUpdate = new Error(`409: ${JSON.stringify({ detail: { code: 'changed', message: CONFLICT } })}`);
await clickEvent('Dentist');
await act(async () => [...document.querySelectorAll('.alm-side button')].find(b => b.textContent === 'Delete').click()); await flush(2);
calls.length = 0;
await act(async () => { $('.confirm-ok').click(); }); await flush();
const dl = calls.filter(c => c.path === '/cal/events/delete');
check('stale delete is refused once and warned', dl.length === 1 && dl[0].body.expect.notesDigest === DIGEST && dl[0].body.expect.calendarId === 'p'
  && $('.alm-toast')?.textContent.startsWith('Not saved: This event was changed'), $('.alm-toast')?.textContent);
check('stale delete leaves the event open', $('.alm-side')?.textContent.includes('Dentist'));
failUpdate = null;
if ($('.confirm')) await act(async () => { $('.confirm-cancel').click(); });
await flush(2);

// ---- travel: on-demand ETA + leave-by in details (synthetic backend; no Maps)
const HOME = '123 Private Street, Example City';
const travelOk = (ref, minutes = 27, extra = {}) => ({ event: { id: ref.get('id'), occurrence: ref.get('occurrence'), start: ref.get('occurrence') },
  travel: { minutes, transport: 'driving', origin: 'home', originLabel: 'home', departBy: mod.isoLocal(mod.addMinutes(new Date(ref.get('occurrence')), -minutes)), source: 'apple_maps', ...extra },
  location: HOME, origin_address: HOME });   // extra fields a misbehaving server might add; the panel must not render them
const travelCalls = () => calls.filter(c => c.path.startsWith('/cal/travel'));
const travelBox = () => $('[data-testid=travel]');
const tbtn = name => [...(travelBox()?.querySelectorAll('button') || [])].find(b => b.textContent === name);
check('travelEligible: timed + located only', mod.travelEligible({ allDay: false, location: 'Office' }) && !mod.travelEligible({ allDay: true, location: 'Office' })
  && !mod.travelEligible({ allDay: false, location: '  ' }) && !mod.travelEligible({ allDay: false }));
check('travelSummary never names an address', mod.travelSummary({ minutes: 27, transport: 'driving', origin: 'home', originLabel: HOME }) === '27 min driving from home · Apple Maps'
  && mod.travelSummary({ minutes: 9, transport: 'walking', origin: 'previous_event', originLabel: 'Lunch' }) === '9 min walking from “Lunch” · Apple Maps'
  && mod.travelSummary({ minutes: 30, transport: 'driving', origin: 'fixed', originLabel: null }) === '30 min (fixed travel time)');
check('travelStaleness: changed start, old check, fresh', (() => { const r = { event: { start: '2026-11-28T10:00:00-05:00' }, at: 1000 };
  return mod.travelStaleness(r, { start: '2026-11-28T10:30:00-05:00' }, 1000) === 'changed' && mod.travelStaleness(r, { start: '2026-11-28T15:00:00Z' }, 1000 + mod.TRAVEL_STALE_MS + 1) === 'old'
    && mod.travelStaleness(r, { start: '2026-11-28T15:00:00Z' }, 1000 + mod.TRAVEL_STALE_MS) === ''; })());
check('no travel section for an event without a location', !travelBox());
calls.length = 0;
await clickEvent('Site visit');
check('read-only located event offers a travel check, without asking yet', tbtn('Check travel time') && travelCalls().length === 0, JSON.stringify(travelCalls()));
let releaseTravel;
travelResp = q => new Promise(r => { releaseTravel = () => r(travelOk(q)); });
await act(async () => tbtn('Check travel time').click()); await flush(2);
const tc = travelCalls()[0];
check('check asks the Mac once for this occurrence', travelCalls().length === 1 && new URLSearchParams(tc.path.split('?')[1]).get('id') === 'E5'
  && new URLSearchParams(tc.path.split('?')[1]).get('occurrence') === at(16) && !tc.method && tc.timeoutMs >= 30000, JSON.stringify(tc));
check('shows progress while Apple Maps is asked', travelBox().textContent.includes('Checking Apple Maps'));
await act(async () => releaseTravel()); await flush();
const leave = mod.addMinutes(new Date(at(16)), -27).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' });
check('shows leave-by and ETA from home', travelBox().textContent.includes(`Leave by ${leave}`) && travelBox().textContent.includes('27 min driving from home · Apple Maps')
  && travelBox().textContent.includes('Checked'), travelBox().textContent);
check('no address is shown, even when the reply carries one', !text().includes('Private Street'));
check('opening details again does not re-ask on its own', travelCalls().length === 1);
// stale: the check gets old
const realNow = Date.now;
Date.now = () => realNow() + mod.TRAVEL_STALE_MS + 60000;
await act(async () => { [...$$('.alm-bar button')].find(b => b.title === 'Refresh').click(); }); await flush();
check('an old check is marked out of date', travelBox().textContent.includes('may be out of date') && tbtn('Check again'));
Date.now = realNow;
// stale: the Mac reports a different start than the panel shows
travelResp = q => ({ ...travelOk(q), event: { id: 'E5', occurrence: at(16), start: at(16, 30) } });
await act(async () => tbtn('Check again').click()); await flush();
check('a different start on the Mac hides the leave-by', travelBox().textContent.includes('no longer applies') && !travelBox().textContent.includes('Leave by') && tbtn('Check again'));
// unavailable
travelResp = q => ({ event: { id: 'E5', occurrence: at(16), start: at(16) }, travel: null, reason: 'no_origin', message: "Add a home address in Almanac's Travel settings on the Mac." });
await act(async () => tbtn('Check again').click()); await flush();
check('unavailable reason is explained without a retry', travelBox().textContent.includes('Add a home address') && !tbtn('Try again') && !tbtn('Check again'));
// timeout from the route, then a successful retry
await clickEvent('Client breakfast');
travelResp = () => { throw new Error('504: {"detail":{"code":"timeout","message":"Almanac didn\'t answer in time. Try again."}}'); };
await act(async () => tbtn('Check travel time').click()); await flush();
check('timeout shows a retry', travelBox().textContent.includes("Couldn't check travel time: Almanac didn't answer in time.") && tbtn('Try again'), travelBox()?.textContent);
travelResp = q => ({ event: { id: 'E6', occurrence: at(8), start: at(8) }, travel: null, reason: 'timeout', message: "Apple Maps didn't answer in time. Try again." });
await act(async () => tbtn('Try again').click()); await flush();
check('Apple Maps timeout also offers a retry', travelBox().textContent.includes("Apple Maps didn't answer") && tbtn('Try again'));
travelResp = q => travelOk(q, 12, { origin: 'previous_event', originLabel: 'Gym' });
await act(async () => tbtn('Try again').click()); await flush();
check('retry shows the estimate from the previous event', travelBox().textContent.includes('12 min driving from “Gym”'));
// a reply for another event is refused
travelResp = () => ({ event: { id: 'E5', occurrence: at(16), start: at(16) }, travel: { minutes: 99, transport: 'driving', origin: 'home', originLabel: 'home', departBy: at(14), source: 'apple_maps' } });
await act(async () => tbtn('Check again').click()); await flush();
check('mismatched reply is an error, not an estimate', travelBox().textContent.includes('different event') && !travelBox().textContent.includes('99 min'));
// late reply fence: E5's slow answer must not land on E6
await clickEvent('Site visit');
travelResp = q => new Promise(r => { releaseTravel = () => r(travelOk(q, 41)); });
await act(async () => tbtn('Check travel time').click()); await flush(2);
const releaseE5 = releaseTravel;
await clickEvent('Client breakfast');
check('switching events resets the travel section', tbtn('Check travel time') && !travelBox().textContent.includes('41 min'));
travelResp = q => travelOk(q, 7);
await act(async () => tbtn('Check travel time').click()); await flush();
await act(async () => releaseE5()); await flush();
check('late reply for the previous event is ignored', travelBox().textContent.includes('7 min driving') && !travelBox().textContent.includes('41 min'), travelBox().textContent);
travelResp = undefined;
await clickEvent('Dentist');

// complete reminder asks
const check1 = $$('.alm-check')[0];
await act(async () => { check1.click(); }); await flush(2);
check('reminder checkbox asks first', $('.confirm')?.textContent.includes('as done?'));
calls.length = 0;
await act(async () => { $('.confirm-ok').click(); }); await flush();
check('confirmed reminder completion sends id and title', calls.some(c => c.path === '/cal/reminders/complete' && c.body.id && c.body.title));

// Days view with 14
const daysBtn = [...document.querySelectorAll('.alm-seg button')].find(b => b.textContent === 'Days');
await act(async () => { daysBtn.click(); }); await flush();
const sel = $('select[aria-label="Number of days"]');
await act(async () => { sel.value = '14'; sel.dispatchEvent(new window.Event('change', { bubbles: true })); }); await flush();
check('Days view shows 14 columns, persisted', $$('.alm-dayhead').length === 14 && ctx.storage._m['almanac:count'] === 14 && ctx.storage._m['almanac:view'] === 'days');
check('columns keep an 80px minimum', $('.alm-grid').style.gridTemplateColumns.includes('minmax(80px, 1fr)'));
// month
const monthBtn = [...document.querySelectorAll('.alm-seg button')].find(b => b.textContent === 'Month');
await act(async () => { monthBtn.click(); }); await flush();
check('Month view has 42 cells', $$('.alm-mcell').length === 42);

// ---- round 3: helpers
const nyc = Intl.DateTimeFormat().resolvedOptions().timeZone;
check('agendaDays groups, skips empty days, repeats multi-day', (() => {
  const d0 = new Date(2026, 10, 2);
  const ev = [{ title: 'trip', allDay: true, start: mod.isoLocal(new Date(2026, 10, 2)), end: mod.isoLocal(new Date(2026, 10, 5)) },
    { title: 'late', allDay: false, start: mod.isoLocal(new Date(2026, 10, 2, 15)), end: mod.isoLocal(new Date(2026, 10, 2, 16)) },
    { title: 'night', allDay: false, start: mod.isoLocal(new Date(2026, 10, 6, 22)), end: mod.isoLocal(new Date(2026, 10, 7, 2)) }];
  const g = mod.agendaDays(ev, [], new Date(2026, 10, 1), 10);
  return g.map(x => x.day.getDate()).join() === '2,3,4,6,7' && g[0].events.map(e => e.title).join() === 'trip,late'
    && mod.timeLabel(ev[2], new Date(2026, 10, 7)).startsWith('until') && mod.timeLabel(ev[2], new Date(2026, 10, 6)) !== 'All day';
})());
check('agendaHeading Today/Tomorrow', mod.agendaHeading(new Date()) === 'Today' && mod.agendaHeading(mod.addDays(new Date(), 1)) === 'Tomorrow');
check('zone label only when the offset differs', mod.needsZoneLabel('Asia/Tokyo', new Date()) === (mod.zoneOffset('Asia/Tokyo', new Date()) !== -new Date().getTimezoneOffset())
  && !mod.needsZoneLabel(nyc, new Date()) && !mod.needsZoneLabel('', new Date()) && !mod.needsZoneLabel('Not/AZone', new Date()), nyc);
check('zoneOffset Kolkata +330, UTC 0', mod.zoneOffset('Asia/Kolkata', new Date()) === 330 && mod.zoneOffset('UTC', new Date()) === 0);
check('wallInZone shows Tokyo clock', mod.wallInZone(new Date('2026-11-05T00:00:00Z'), 'Asia/Tokyo') === '2026-11-05T09:00');
check('fieldsFromDraft in another zone sends clock time + zone', (() => {
  const f = mod.fieldsFromDraft({ original: null, title: 'T', allDay: false, start: '2026-11-05T09:00', end: '2026-11-05T09:45', location: '', notes: '', calendar: '', alert: 'none', timeZone: 'Asia/Tokyo', zoneChanged: true });
  return f.start === '2026-11-05T09:00:00' && f.end === '2026-11-05T09:45:00' && f.timeZone === 'Asia/Tokyo';
})());
check('fieldsFromDraft floating sends timeZone null', mod.fieldsFromDraft({ original: { id: 1 }, title: 'T', allDay: false, start: '2026-11-05T09:00', end: '2026-11-05T10:00', location: '', notes: '', calendar: '', alert: 'keep', timeZone: '', zoneChanged: true }).timeZone === null);
check('fieldsFromDraft in this zone sends offset and no zone unless changed', (() => {
  const f = mod.fieldsFromDraft({ original: { id: 1 }, title: 'T', allDay: false, start: '2026-11-05T09:00', end: '2026-11-05T10:00', location: '', notes: '', calendar: '', alert: 'keep', timeZone: nyc, zoneChanged: false });
  return /[+-]\d\d:\d\d$/.test(f.start) && !('timeZone' in f);
})());
check('draftFor a Tokyo event shows Tokyo clock times', mod.draftFor({ title: 'x', allDay: false, start: '2026-11-05T00:00:00Z', end: '2026-11-05T00:45:00Z', timeZone: 'Asia/Tokyo' }).start === '2026-11-05T09:00');

// ---- round 3: list view
const listBtn = [...document.querySelectorAll('.alm-seg button')].find(b => b.textContent === 'List');
calls.length = 0;
await act(async () => { listBtn.click(); }); await flush();
check('List view groups by day with Today heading', $('[data-testid=list-view]') && $('.alm-lday')?.textContent.startsWith('Today') && $$('[data-testid=list-row]').length >= 3, text().slice(0, 200));
const evq = calls.filter(c => c.path.startsWith('/cal/events?')).pop();
check('List view loads 30 days', evq && (new Date(new URLSearchParams(evq.path.split('?')[1]).get('end')) - new Date(new URLSearchParams(evq.path.split('?')[1]).get('start'))) / 86400000 >= 29.9);
const tokyoRow = $$('[data-testid=list-row]').find(n => n.textContent.includes('Tokyo sync'));
check('List row shows the event zone when it differs', tokyoRow && (mod.needsZoneLabel('Asia/Tokyo', new Date()) ? tokyoRow.textContent.includes('Tokyo time') : true));
const more = [...document.querySelectorAll('.alm-list button')].find(b => b.textContent.startsWith('Show 30 more'));
calls.length = 0;
await act(async () => { more.click(); }); await flush();
const evq2 = calls.filter(c => c.path.startsWith('/cal/events?')).pop();
check('Show more extends to 60 days', evq2 && (new Date(new URLSearchParams(evq2.path.split('?')[1]).get('end')) - new Date(new URLSearchParams(evq2.path.split('?')[1]).get('start'))) / 86400000 >= 59.9);
await act(async () => { tokyoRow.click(); }); await flush();
check('details show the event’s own time zone', !mod.needsZoneLabel('Asia/Tokyo', new Date()) || ($('[data-testid=zone-line]')?.textContent.includes('Tokyo time')));

// ---- round 3: search
const box = $('input[aria-label="Search events"]');
const setVal = (el, v) => { const proto = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value'); proto.set.call(el, v); el.dispatchEvent(new window.Event('input', { bubbles: true })); };
calls.length = 0;
await act(async () => { setVal(box, 'board'); }); await flush(2);
await act(async () => { await new Promise(r => setTimeout(r, 350)); }); await flush();
check('search results replace the calendar', $('[data-testid=search-results]') && text().includes('Upcoming · 1') && calls.some(c => c.path === '/cal/search?query=board'));
ctx.storage._m['almanac:hidden'] = [];
const hit = $$('[data-testid=search-results] [data-testid=list-row]')[0];
await act(async () => { hit.dispatchEvent(new window.MouseEvent('dblclick', { bubbles: true })); }); await flush();
check('double-click opens the day and clears the search', !$('[data-testid=search-results]') && box.value === '' && ctx.storage._m['almanac:view'] === 'day');

// ---- round 3: templates
const tsel = $('select[aria-label="New from template"]');
calls.length = 0;
await act(async () => { tsel.value = 'Gym'; tsel.dispatchEvent(new window.Event('change', { bubbles: true })); }); await flush();
const ap = calls.find(c => c.path === '/cal/templates/apply');
check('template asks the Mac to fill the event (nothing saved)', ap && ap.body.template === 'Gym' && /^\d{4}-\d\d-\d\d$/.test(ap.body.fields.start) && !calls.some(c => c.path === '/cal/events/create'));
check('template opens the editor prefilled', $('.dialog') && $('.dialog input').value === 'Gym' && [...$$('.dialog input')].some(i => i.value === 'Equinox'));
calls.length = 0;
const addBtn = [...document.querySelectorAll('.dialog button')].find(b => b.textContent === 'Add event');
await act(async () => { addBtn.click(); }); await flush();
const cr = calls.find(c => c.path === '/cal/events/create');
check('saving the template event creates it with the template fields', cr && cr.body.fields.title === 'Gym' && cr.body.fields.location === 'Equinox' && cr.body.fields.alertMinutes === 30, JSON.stringify(cr?.body));

// ---- calendar identity: same-named calendars in several accounts (two accounts are both called "Exchange")
check('groupCalendars keeps same-named accounts apart by account id', (() => {
  const g = mod.groupCalendars([{ id: 'a', title: 'Work', account: 'Exchange', accountId: 'x1' }, { id: 'b', title: 'Work', account: 'Exchange', accountId: 'x2' }, { id: 'c', title: 'Home', account: 'iCloud', accountId: 'i' }]);
  return g.length === 3 && g.map(x => x.account).join() === 'Exchange,Exchange,iCloud' && g[0].key !== g[1].key;
})());
check('calendarLabel adds the account only for shared names', (() => {
  const cs = [{ id: 'a', title: 'Work', account: 'iCloud' }, { id: 'b', title: 'work', account: 'Exchange' }, { id: 'c', title: 'Home', account: 'iCloud' }];
  return mod.calendarLabel(cs[0], cs) === 'Work (iCloud)' && mod.calendarLabel(cs[1], cs) === 'work (Exchange)' && mod.calendarLabel(cs[2], cs) === 'Home';
})());
check('new event without a known default sends no calendar (the Mac uses its own default)', (() => {
  const d = mod.draftFor(null, new Date(2026, 10, 5, 9), undefined);
  const f = mod.fieldsFromDraft({ ...d, title: 'x' });
  return d.calendarId === '' && !('calendarId' in f) && !('calendar' in f);
})());
check('editing: moving between same-named calendars sends only the new calendarId', (() => {
  const d = mod.draftFor({ id: 'E', title: 'T', allDay: false, start: at(9), end: at(10), calendar: 'Work', calendarId: 'wi', account: 'iCloud' });
  const moved = mod.fieldsFromDraft({ ...d, calendarId: 'w', calendar: 'Work' }), kept = mod.fieldsFromDraft(d);
  return JSON.stringify(moved) === '{"calendarId":"w"}' && !Object.keys(kept).length;
})());
check('an older event without calendarId still compares by name', !('calendar' in mod.fieldsFromDraft(mod.draftFor({ id: 'E', title: 'T', allDay: false, start: at(9), end: at(10), calendar: 'Work' }))));

calendarsResp = { calendars: [
  { id: 'p', title: 'Personal', account: 'iCloud', accountId: 'src-ic', writable: true, color: '#3b82f6' },
  { id: 'wi', title: 'Work', account: 'iCloud', accountId: 'src-ic', writable: true, color: '#0ea5e9' },
  { id: 'w', title: 'Work', account: 'Exchange', accountId: 'src-ex1', writable: true, color: '#ef4444' },
  { id: 'w2', title: 'Work', account: 'Exchange', accountId: 'src-ex2', writable: false, color: '#a855f7' },
  { id: 'h', title: 'Holidays', account: 'Subscribed', accountId: 'src-sub', writable: false, color: '#22c55e' }], default: 'Personal', defaultId: 'p' };
events = [
  { id: 'D1', occurrence: at(9), title: 'iCloud work', start: at(9), end: at(10), allDay: false, calendar: 'Work', calendarId: 'wi', color: '#0ea5e9', account: 'iCloud', editable: true, recurring: false, attachments: 0 },
  { id: 'D2', occurrence: at(11), title: 'Exchange work', start: at(11), end: at(12), allDay: false, calendar: 'Work', calendarId: 'w', color: '#ef4444', account: 'Exchange', editable: true, recurring: false, attachments: 0 },
  { id: 'D3', occurrence: at(15), title: 'Shared work', start: at(15), end: at(16), allDay: false, calendar: 'Work', calendarId: 'w2', color: '#a855f7', account: 'Exchange', editable: false, recurring: false, attachments: 0 },
];
ctx.storage._m = {};
await act(async () => root.unmount());
const rootD = createRoot(document.getElementById('root'));
await act(async () => rootD.render(page.render())); await flush();
check('sidebar shows both same-named accounts and labels same-named calendars with their account',
  [...$$('.alm-nav .alm-acct span')].map(n => n.textContent).join('|') === 'Calendars|Exchange|Exchange|iCloud|Subscribed|Reminders'
  && $$('.alm-nav input[aria-label="Work (iCloud)"]').length === 1 && $$('.alm-nav input[aria-label="Work (Exchange)"]').length === 2
  && $$('.alm-nav input[aria-label="Personal"]').length === 1, [...$$('.alm-nav input')].map(i => i.getAttribute('aria-label')).join('|'));
await act(async () => { $('.alm-nav input[aria-label="Work (iCloud)"]').click(); }); await flush();
check('hiding one "Work" hides only that calendar', !$('.alm-main').textContent.includes('iCloud work') && $('.alm-main').textContent.includes('Exchange work')
  && $('.alm-main').textContent.includes('Shared work') && JSON.stringify(ctx.storage._m['almanac:hidden']) === '["wi"]');
await act(async () => { $('.alm-nav input[aria-label="Work (iCloud)"]').click(); }); await flush();
check('read-only "Work" has no drag handle', !$$('.alm-ev').find(n => n.textContent.includes('Shared work'))?.querySelector('.alm-handle')
  && !!$$('.alm-ev').find(n => n.textContent.includes('Exchange work'))?.querySelector('.alm-handle'));

const typeTitle = async v => { await act(async () => { const i = $('.dialog input'); Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value').set.call(i, v); i.dispatchEvent(new window.Event('input', { bubbles: true })); }); };
const pickCalendar = async v => { await act(async () => { const s = $('.dialog select[aria-label="Calendar"]'); s.value = v; s.dispatchEvent(new window.Event('change', { bubbles: true })); }); };
await act(async () => { button('New event').click(); }); await flush(2);
const calSel = () => $('.dialog select[aria-label="Calendar"]');
check('editor lists writable calendars by id with their accounts; read-only ones are left out',
  [...calSel().options].map(o => o.value).join() === 'p,wi,w' && [...calSel().options].map(o => o.textContent).join('|') === 'Personal (iCloud)|Work (iCloud)|Work (Exchange)'
  && calSel().value === 'p', [...calSel().options].map(o => `${o.value}=${o.textContent}`).join('|'));
await typeTitle('Standup'); await pickCalendar('w');
check('picking the second "Work" selects it, not the first', calSel().value === 'w');
calls.length = 0;
await act(async () => { button('Add event').click(); }); await flush();
const crW = calls.find(c => c.path === '/cal/events/create');
check('new event goes to the chosen calendar by id', crW?.body.fields.calendarId === 'w' && !('calendar' in crW.body.fields) && crW.body.fields.title === 'Standup', JSON.stringify(crW?.body));

templateFields = { title: 'Review', start: at(14, 0, 1), end: at(15, 0, 1), calendar: 'Work', calendarId: 'w' };
await act(async () => { const t = $('select[aria-label="New from template"]'); t.value = 'Gym'; t.dispatchEvent(new window.Event('change', { bubbles: true })); }); await flush();
check('template calendar is kept by id', calSel()?.value === 'w');
calls.length = 0;
await act(async () => { button('Add event').click(); }); await flush();
check('template event is created in that calendar', calls.find(c => c.path === '/cal/events/create')?.body.fields.calendarId === 'w');

// An older Mac answers with a calendar name only; the panel sends the name and the Mac refuses the ambiguity.
templateFields = { title: 'Review', start: at(14, 0, 1), end: at(15, 0, 1), calendar: 'Work' };
createHook = body => {
  if (body.fields.calendar && !body.fields.calendarId) throw new Error(`422: ${JSON.stringify({ detail: { code: 'ambiguous_calendar', message: '"Work" matches 3 calendars. Pass calendarId to choose one.' } })}`);
  return { event: null };
};
await act(async () => { const t = $('select[aria-label="New from template"]'); t.value = 'Gym'; t.dispatchEvent(new window.Event('change', { bubbles: true })); }); await flush();
check('a name without an id is shown as the Mac\'s choice, not as some other calendar', calSel()?.value === '' && calSel().options[0].textContent === 'Work (chosen on the Mac)');
calls.length = 0;
await act(async () => { button('Add event').click(); }); await flush();
const amb = calls.find(c => c.path === '/cal/events/create');
check('ambiguous name is refused and shown; nothing else is tried', amb?.body.fields.calendar === 'Work' && !('calendarId' in amb.body.fields)
  && $('.dialog .alm-err')?.textContent.includes('matches 3 calendars') && calls.filter(c => c.path === '/cal/events/create').length === 1);
await pickCalendar('wi');
calls.length = 0; createHook = null;
await act(async () => { button('Add event').click(); }); await flush();
check('after choosing, the event goes to that calendar by id', calls.find(c => c.path === '/cal/events/create')?.body.fields.calendarId === 'wi' && !$('.dialog'));

// Edit an event in iCloud "Work" and move it to Exchange "Work".
await (async () => { const el = $$('.alm-ev').find(n => n.textContent.includes('iCloud work')); await act(async () => { for (const type of ['pointerdown', 'pointerup']) fire(el, type, { clientX: 5, clientY: 5 }); }); await flush(); })();
await act(async () => button('Edit').click()); await flush(2);
check('editing shows the event\'s own calendar', calSel().value === 'wi');
await pickCalendar('w');
calls.length = 0;
await act(async () => button('Save changes').click()); await flush();
const mv = calls.find(c => c.path === '/cal/events/update');
check('moving between same-named calendars sends the target id with the reviewed snapshot', JSON.stringify(mv?.body.fields) === '{"calendarId":"w"}'
  && mv.body.event.id === 'D1' && mv.body.expect.title === 'iCloud work', JSON.stringify(mv?.body));
const delBtn = [...document.querySelectorAll('.alm-side button')].find(b => b.textContent === 'Delete');
await act(async () => { delBtn.click(); }); await flush(2);
check('delete confirmation names the account', $('.confirm')?.textContent.includes('in Work (iCloud)') || $('.confirm')?.textContent.includes('in Work (Exchange)'), $('.confirm')?.textContent);
await act(async () => { $('.confirm-cancel').click(); }); await flush(2);

// Uncertain create: keep the draft, never replay, require reload + human check.
await act(async () => button('New event').click()); await flush(2);
await typeTitle('Uncertain synthetic create');
createHook = () => { throw new Error('504: {"detail":{"code":"timeout","message":"Command timed out","uncertain":true}}'); };
calls.length = 0;
await act(async () => button('Add event').click()); await flush();
check('uncertain create retains draft and explains reconciliation', $('.dialog input')?.value === 'Uncertain synthetic create'
  && text().includes('may or may not have been made') && !!button('Reload to reconcile'));
check('all desktop bridge deadlines exceed the server deadline', calls.every(c => c.timeoutMs > 30000));
await act(async () => button('Add event').click()); await flush();
check('second Save cannot replay an uncertain create', calls.filter(c => c.path === '/cal/events/create').length === 1);
check('acknowledgement disabled before a successful reconciliation read', button("I've checked the outcome")?.disabled === true);
await act(async () => button('Keep draft and check calendar').click()); await flush(2);
check('reconciliation controls accessible outside modal', !$('.dialog') && !!button('Reload to reconcile'));
const reconciliationNow = Date.now;
Date.now = () => reconciliationNow() + 180000; // deterministic deadline expiry, no wall-clock wait
await act(async () => button('Reload to reconcile')?.click()); await flush();
Date.now = reconciliationNow;
check('reconciliation reads only and still awaits human check', calls.filter(c => c.path === '/cal/events/create').length === 1
  && button("I've checked the outcome")?.disabled === false && !!button('Reload to reconcile'));
await act(async () => button("I've checked the outcome")?.click()); await flush(2);
check('human check clears uncertainty without repeating the write', !button('Reload to reconcile')
  && calls.filter(c => c.path === '/cal/events/create').length === 1);
check('draft restored after review without submitting again', $('.dialog input')?.value === 'Uncertain synthetic create');
await act(async () => button('Cancel').click()); await flush(2);
createHook = null;

// no access state
statusResp = { ok: true, calendarAccess: false };
await act(async () => rootD.unmount());
const root2 = createRoot(document.getElementById('root'));
await act(async () => root2.render(page.render())); await flush();
check('no-access state explains the Mac setup', text().includes('needs calendar access') && text().includes('Internet Accounts'));

console.log(`\n${passes} passed, ${failures} failed`);
process.exit(failures ? 1 : 0);
