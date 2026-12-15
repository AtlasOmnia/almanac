// Almanac calendar panel for the Hermes desktop app (DEVELOPMENT.md).
// Runs in the Hermes window on the Mac or on a remote client (e.g. the Windows PC connected to the Mac);
// every request goes to the Mac's almanac plugin (/api/plugins/almanac/cal/...), which uses the Almanac app and the
// Mac's calendar accounts. Changes made by dragging, deleting, removing files or completing reminders are confirmed
// first; edits carry the reviewed title/start/end so the Mac refuses if the event changed meanwhile.
import React from 'react';
import {
  useQuery, useQueryClient, ROUTES_AREA, SIDEBAR_NAV_AREA, Button, Input, Textarea, Checkbox, Badge, Separator,
  GlyphSpinner, EmptyState, ErrorState, Codicon, ConfirmDialog, Dialog, DialogContent, DialogHeader, DialogTitle,
  DialogFooter, Select, SelectContent, SelectItem, SelectTrigger, SelectValue,
} from '@hermes/plugin-sdk';
import { jsx, jsxs, Fragment } from 'react/jsx-runtime';

const ID = 'almanac';
const HOUR = 44;            // px per hour
const SNAP = 15;            // minutes
const MIN_COL = 80;         // px, matches the apps' 1–14 day view
const quiet = { retry: false, refetchOnWindowFocus: true };
export const BRIDGE_TIMEOUT_MS = 45000; // above the server's 30 s and command's 25 s deadlines

// ---------- dates ----------
const pad = n => String(n).padStart(2, '0');
export function startOfDay(d) { const x = new Date(d); x.setHours(0, 0, 0, 0); return x; }
export function addDays(d, n) { const x = new Date(d); x.setDate(x.getDate() + n); return x; }
export function addMinutes(d, n) { return new Date(new Date(d).getTime() + n * 60000); }
export function startOfWeek(d) { const x = startOfDay(d); return addDays(x, -x.getDay()); }
export function sameDay(a, b) { return a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate(); }
export function isoLocal(d) {
  const off = -d.getTimezoneOffset(), sign = off >= 0 ? '+' : '-', a = Math.abs(off);
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}:00${sign}${pad(Math.floor(a / 60))}:${pad(a % 60)}`;
}
const dateOnly = d => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
const inputValue = d => `${dateOnly(d)}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
const fmtTime = d => d.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' });
const fmtDay = d => d.toLocaleDateString([], { weekday: 'short', month: 'short', day: 'numeric' });
export const snapMinutes = m => Math.round(m / SNAP) * SNAP;
export const clampDays = n => Math.min(14, Math.max(1, Math.round(Number(n) || 1)));

// ---------- event dates ----------
// All-day events are days on the Mac: `startDate`/`endDate` (inclusive) from the Mac, else the date part of start/end
// (the Mac writes them in its own zone). Never the instant read in this computer's zone, which can be another day.
// Floating events (timed, no timeZone) keep the Mac's clock time on every computer. Grid positions are clock minutes,
// so a 23- or 25-hour DST day still puts 10:00 at the 10:00 line.
export function parseDay(s) { const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(String(s || '')); return m ? new Date(+m[1], +m[2] - 1, +m[3]) : null; }
function wallDate(s) {
  const m = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})(?::(\d{2}))?/.exec(String(s || ''));
  return m ? new Date(+m[1], +m[2] - 1, +m[3], +m[4], +m[5], +(m[6] || 0)) : new Date(s);
}
const floating = e => !e.allDay && !e.timeZone;
export function allDaySpan(e) {
  const first = parseDay(e.startDate || e.start) || startOfDay(new Date(e.start));
  let last = parseDay(e.endDate || e.end) || first;
  // Without endDate, an end exactly at a midnight after the start is exclusive (the Mac's own ends are 23:59:59).
  if (!e.endDate && last > first && /^\d{4}-\d\d-\d\dT00:00(?::00(?:\.0+)?)?(?:Z|[+-]\d\d:?\d\d)?$/.test(String(e.end))) last = addDays(last, -1);
  return { first, last: last < first ? first : last };
}
export function evStart(e) { return e.allDay ? allDaySpan(e).first : floating(e) ? wallDate(e.start) : new Date(e.start); }
/** End as an instant; for all-day events the midnight after the last day. */
export function evEnd(e) { return e.allDay ? addDays(allDaySpan(e).last, 1) : floating(e) ? wallDate(e.end) : new Date(e.end); }
export function onDay(e, day) {
  const d = startOfDay(day), next = addDays(d, 1), s = evStart(e), en = evEnd(e);
  return s < next && (en > d || (+s === +en && s >= d));
}
/** Clock minutes since `day`'s midnight, 0…1440 (clamped to the day). */
export function minuteOfDay(date, day) {
  const d = startOfDay(day);
  if (date <= d) return 0;
  if (date >= addDays(d, 1)) return 1440;
  return date.getHours() * 60 + date.getMinutes() + date.getSeconds() / 60;
}
export function atMinute(day, minutes) { const x = startOfDay(day); x.setHours(0, minutes, 0, 0); return x; }
export const dayDiff = (a, b) => Math.round((startOfDay(b) - startOfDay(a)) / 86400000);
/** A write value for `date` on event `e`: the Mac's clock (no offset) for floating events, else an exact time. */
export function wireTime(e, date) { return floating(e) ? `${dateOnly(date)}T${pad(date.getHours())}:${pad(date.getMinutes())}:00` : isoLocal(date); }
/** Drag move: the start moves by clock days/minutes, the end keeps the real length. */
export function movedTimes(e, dayShift, minutes) {
  const s0 = evStart(e), e0 = evEnd(e), s = new Date(s0);
  s.setDate(s.getDate() + dayShift); s.setMinutes(s.getMinutes() + minutes);
  return { start: s, end: new Date(s.getTime() + (e0 - s0)) };
}
export function resizedEnd(e, minutes) {
  const s = evStart(e), en = new Date(evEnd(e)); en.setMinutes(en.getMinutes() + minutes);
  return new Date(Math.max(en.getTime(), Math.min(+evEnd(e), s.getTime() + 15 * 60000)));
}
function allDayText(e) { const { first, last } = allDaySpan(e); return `${fmtDay(first)}${+last !== +first ? ` – ${fmtDay(last)}` : ''} (all day)`; }

export function visibleDays(view, anchor, count) {
  if (view === 'day') return [startOfDay(anchor)];
  if (view === 'week') { const s = startOfWeek(anchor); return Array.from({ length: 7 }, (_, i) => addDays(s, i)); }
  if (view === 'days') { const s = startOfDay(anchor); return Array.from({ length: clampDays(count) }, (_, i) => addDays(s, i)); }
  const first = new Date(anchor.getFullYear(), anchor.getMonth(), 1);
  const s = startOfWeek(first);
  return Array.from({ length: 42 }, (_, i) => addDays(s, i));
}

export function stepAnchor(view, anchor, count, dir) {
  if (view === 'day') return addDays(anchor, dir);
  if (view === 'week') return addDays(anchor, 7 * dir);
  if (view === 'days') return addDays(anchor, clampDays(count) * dir);
  return new Date(anchor.getFullYear(), anchor.getMonth() + dir, 1);
}

// Overlap columns (same algorithm as the Mac/Windows/iPhone apps).
export function layoutColumns(spans) {
  const result = spans.map(() => ({ column: 0, count: 1 }));
  const order = spans.map((_, i) => i).sort((a, b) => spans[a].start - spans[b].start || spans[b].end - spans[a].end);
  let ends = [], cluster = [], clusterEnd = -Infinity;
  const flush = () => { cluster.forEach(c => { result[c.i] = { column: c.col, count: Math.max(1, ends.length) }; }); cluster = []; ends = []; };
  for (const i of order) {
    const s = spans[i];
    if (s.start >= clusterEnd) { flush(); clusterEnd = -Infinity; }
    let col = ends.findIndex(e => e <= s.start);
    if (col === -1) { ends.push(s.end); col = ends.length - 1; } else ends[col] = s.end;
    cluster.push({ i, col }); clusterEnd = Math.max(clusterEnd, s.end);
  }
  flush();
  return result;
}

export function placeReminders(reminders, days, now = new Date()) {
  const today = startOfDay(now), out = [];
  for (const r of reminders || []) {
    if (!r.due) continue;
    const due = r.dueHasTime ? new Date(r.due) : parseDay(r.due);
    if (!due || Number.isNaN(due.getTime())) continue;
    const overdue = r.dueHasTime ? due < now : startOfDay(due) < today;
    const day = overdue ? today : startOfDay(due);
    if (!days.some(d => sameDay(d, day))) continue;
    out.push({ r, day, overdue, timed: r.dueHasTime && !overdue, minute: due.getHours() * 60 + due.getMinutes() });
  }
  return out;
}

// ---------- list view (FEATURES-3 §7) ----------
export const LIST_SPAN = 30, LIST_MAX = 365;
const dueDate = r => (r.dueHasTime ? new Date(r.due) : parseDay(r.due));
export function agendaDays(events, reminders, from, span) {
  const start = startOfDay(from), out = [];
  const n = Math.min(Math.max(1, span), LIST_MAX);
  for (let i = 0; i < n; i++) {
    const day = addDays(start, i), next = addDays(day, 1);
    const evs = (events || []).filter(e => onDay(e, day))
      .sort((a, b) => (a.allDay !== b.allDay ? (a.allDay ? -1 : 1) : (evStart(a) - evStart(b)) || a.title.localeCompare(b.title)));
    const rems = (reminders || []).filter(r => r.due && dueDate(r) >= day && dueDate(r) < next).sort((a, b) => dueDate(a) - dueDate(b));
    if (evs.length || rems.length) out.push({ day, events: evs, reminders: rems });
  }
  return out;
}
export function agendaHeading(day, now = new Date()) {
  if (sameDay(day, now)) return 'Today';
  if (sameDay(day, addDays(now, 1))) return 'Tomorrow';
  if (sameDay(day, addDays(now, -1))) return 'Yesterday';
  const o = { weekday: 'long', month: 'long', day: 'numeric' };
  if (day.getFullYear() !== now.getFullYear()) o.year = 'numeric';
  return day.toLocaleDateString([], o);
}
export function timeLabel(e, day) {
  if (e.allDay) return 'All day';
  const s = evStart(e), en = evEnd(e), d0 = startOfDay(day), d1 = addDays(d0, 1);
  if (s >= d0) return fmtTime(s);
  if (en <= d1) return `until ${fmtTime(en)}`;
  return 'All day';
}

// ---------- time zones (FEATURES-3 §8) ----------
export const COMMON_ZONES = [['Pacific/Honolulu', 'Honolulu'], ['America/Anchorage', 'Anchorage'], ['America/Los_Angeles', 'Los Angeles'],
  ['America/Denver', 'Denver'], ['America/Phoenix', 'Phoenix'], ['America/Chicago', 'Chicago'], ['America/New_York', 'New York'],
  ['America/Puerto_Rico', 'San Juan'], ['America/Mexico_City', 'Mexico City'], ['America/Bogota', 'Bogotá'], ['America/Sao_Paulo', 'São Paulo'],
  ['Europe/London', 'London'], ['Europe/Madrid', 'Madrid'], ['Europe/Paris', 'Paris'], ['Europe/Berlin', 'Berlin'], ['Europe/Rome', 'Rome'],
  ['Europe/Athens', 'Athens'], ['Africa/Cairo', 'Cairo'], ['Africa/Johannesburg', 'Johannesburg'], ['Europe/Istanbul', 'Istanbul'],
  ['Asia/Dubai', 'Dubai'], ['Asia/Kolkata', 'Mumbai / Delhi'], ['Asia/Bangkok', 'Bangkok'], ['Asia/Singapore', 'Singapore'],
  ['Asia/Shanghai', 'Shanghai'], ['Asia/Hong_Kong', 'Hong Kong'], ['Asia/Manila', 'Manila'], ['Asia/Seoul', 'Seoul'], ['Asia/Tokyo', 'Tokyo'],
  ['Australia/Sydney', 'Sydney'], ['Pacific/Auckland', 'Auckland'], ['UTC', 'UTC']];
export const localZone = () => { try { return Intl.DateTimeFormat().resolvedOptions().timeZone || ''; } catch { return ''; } };
export function zoneOffset(zone, date) {   // minutes east of UTC, or null for an unknown zone
  try {
    const p = new Intl.DateTimeFormat('en-US', { timeZone: zone, timeZoneName: 'longOffset' }).formatToParts(date).find(x => x.type === 'timeZoneName');
    const m = /GMT(?:([+-])(\d{1,2})(?::(\d{2}))?)?/.exec(p ? p.value : '');
    if (!m) return null;
    return m[1] ? (m[1] === '-' ? -1 : 1) * (Number(m[2]) * 60 + Number(m[3] || 0)) : 0;
  } catch { return null; }
}
export function needsZoneLabel(zone, date) {
  if (!zone) return false;
  const off = zoneOffset(zone, date);
  return off !== null && off !== -date.getTimezoneOffset();
}
export function zoneCity(zone) { const c = COMMON_ZONES.find(([z]) => z === zone); return c ? c[1] : String(zone || '').split('/').pop().replace(/_/g, ' '); }
export function zoneRange(e) {
  const o = { timeZone: e.timeZone, hour: 'numeric', minute: '2-digit' };
  const s = new Date(e.start).toLocaleTimeString([], o), en = new Date(e.end).toLocaleTimeString([], { ...o, timeZoneName: 'short' });
  return `${s} – ${en} · ${zoneCity(e.timeZone)} time`;
}
export function wallInZone(date, zone) {   // "YYYY-MM-DDTHH:mm" as a clock in `zone` shows it
  const parts = Object.fromEntries(new Intl.DateTimeFormat('en-CA', { timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit',
    hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).formatToParts(date).map(p => [p.type, p.value]));
  return `${parts.year}-${parts.month}-${parts.day}T${parts.hour}:${parts.minute}`;
}

// ---------- sidebar ----------
/** Calendars grouped by account (by account id: two accounts can have the same name), in the Mac's order;
 *  accounts sorted by name, "Other" last. */
export function groupCalendars(calendars) {
  const groups = new Map();
  for (const c of calendars || []) {
    const account = c.account || 'Other', key = c.accountId || account;
    if (!groups.has(key)) groups.set(key, { key, account, calendars: [] });
    groups.get(key).calendars.push(c);
  }
  return [...groups.values()].sort((a, b) => (a.account === 'Other') - (b.account === 'Other') || a.account.localeCompare(b.account)
    || String(a.key).localeCompare(String(b.key)));
}
/** A calendar's name, with its account when another calendar has the same name ("Work (Exchange)"). */
export function calendarLabel(c, calendars) {
  const t = String(c?.title ?? '').toLowerCase();
  const shared = (calendars || []).some(o => o !== c && o.id !== c.id && String(o.title ?? '').toLowerCase() === t);
  return shared && c.account ? `${c.title} (${c.account})` : c.title;
}
/** Events whose calendar isn't hidden. `hidden` is an array of calendar ids. */
export function visibleEvents(events, hidden) {
  if (!hidden || hidden.length === 0) return events || [];
  const h = new Set(hidden);
  return (events || []).filter(e => !h.has(e.calendarId));
}
/** 6×7 days for the mini month containing `month`, starting on Sunday. */
export function miniMonthDays(month) {
  const first = new Date(month.getFullYear(), month.getMonth(), 1);
  const start = startOfWeek(first);
  return Array.from({ length: 42 }, (_, i) => addDays(start, i));
}

// ---------- api ----------
export function errorText(e) {
  const msg = e instanceof Error ? e.message : String(e || '');
  const i = msg.indexOf('{');
  if (i >= 0) { try { const body = JSON.parse(msg.slice(i)); const d = body.detail || body; if (d && d.message) return d.message; } catch {} }
  return msg.replace(/^\d+:\s*/, '') || 'Something went wrong.';
}
/** The Mac's error code (`changed`, `busy`, …) from a failed request, or ''. */
export function errorCode(e) {
  const msg = e instanceof Error ? e.message : String(e || '');
  const i = msg.indexOf('{');
  if (i >= 0) { try { const body = JSON.parse(msg.slice(i)); const d = body.detail || body; if (d && typeof d.code === 'string') return d.code; } catch {} }
  return '';
}
const q = params => Object.entries(params).map(([k, v]) => `${k}=${encodeURIComponent(v)}`).join('&');
const guards = new WeakMap();
const RECOVERY_KEY = 'almanac:uncertain-write';
const RECOVERY_MESSAGE = 'The change may or may not have been made. Reload and check the outcome before trying another change; nothing will be repeated automatically.';
/** One mutation at a time; uncertain outcomes fence *all* writes, including attachments.
 * Stored before dispatch so a page reload cannot silently clear an unacknowledged write.
 * Reads (including POST template expansion) remain available for reconciliation. */
export function createWriteGuard(ctx) {
  let state = null, active = false;
  try { state = ctx.storage?.get?.(RECOVERY_KEY) || null; } catch {}
  const listeners = new Set();
  const publish = value => {
    state = value;
    try { ctx.storage?.set?.(RECOVERY_KEY, value); } catch {}
    for (const listener of listeners) listener(state);
  };
  return {
    get state() { return state; },
    get active() { return active; },
    subscribe(fn) { listeners.add(fn); return () => listeners.delete(fn); },
    async rest(path, options = {}) {
      const write = options.method && options.method !== 'GET' && path.split('?')[0] !== '/cal/templates/apply';
      if (write && (state || active)) throw new Error(RECOVERY_MESSAGE);
      const opts = { ...options, timeoutMs: Math.max(BRIDGE_TIMEOUT_MS, options.timeoutMs || 0) };
      if (write) {
        active = true;
        const query = new URLSearchParams(path.split('?')[1] || '');
        publish({ path: path.split('?')[0], event: options.body?.event || (query.get('id') ? { id: query.get('id'), occurrence: query.get('occurrence') } : null),
          start: options.body?.fields?.start || options.body?.event?.occurrence || query.get('occurrence'),
          settledAfter: Date.now() + opts.timeoutMs, reloaded: false });
      }
      try {
        const result = await ctx.rest(path, opts);
        if (write) publish(null);
        return result;
      } catch (e) {
        if (write) {
          // Only explicit, known pre-write refusals are safe to retry without reconciliation.
          const safe = new Set(['changed', 'bad_request', 'no_access', 'not_found', 'read_only', 'busy',
            'not_installed', 'unknown_calendar', 'ambiguous_calendar', 'calendar_mismatch']);
          if (safe.has(errorCode(e))) publish(null);
          else { publish({ ...state, reloaded: false }); throw new Error(RECOVERY_MESSAGE); }
        }
        throw e;
      } finally { if (write) active = false; }
    },
    async reconcile(read) {
      if (!state || active || Date.now() < state.settledAfter) throw new Error('Wait for the command deadline before reloading to reconcile.');
      const captured = state;
      await read(captured);
      if (state === captured) publish({ ...captured, reloaded: true });
    },
    acknowledge() {
      if (!active && state?.reloaded) publish(null); // human check, never an automatic replay
    },
  };
}
const refOf = e => ({ id: e.id, occurrence: e.occurrence });
// Snapshot key that protects each field an edit overwrites (EditGuard on the Mac checks them before writing).
const PROTECTING_KEY = { allDay: 'allDay', timeZone: 'timeZone', location: 'location', notes: 'notesDigest', url: 'url', calendar: 'calendarId', calendarId: 'calendarId', alertMinutes: 'alertMinutes' };
// Only event details (not list rows) say what the notes, link and alerts are.
const DETAIL_KEYS = new Set(['notesDigest', 'url', 'alertMinutes']);
/** The event as the user last saw it: title/start/end plus each field that `fields` overwrites (`null`: a delete,
 *  everything known). Throws, sending nothing, when a changed field can't be protected. */
export function expectOf(e, fields = {}) {
  const out = { title: e.title, start: e.start, end: e.end };
  const detail = typeof e.notesDigest === 'string';
  const keys = fields === null ? Object.values(PROTECTING_KEY) : Object.keys(fields).map(k => PROTECTING_KEY[k]).filter(Boolean);
  for (const key of new Set(keys)) {
    const known = key === 'calendarId' ? !!e.calendarId : !DETAIL_KEYS.has(key) || detail;
    if (!known) {
      if (fields === null) continue;
      throw new Error('This event’s details from the Mac are incomplete, so this change can’t be checked against newer edits. Nothing was saved; your edits are still here.');
    }
    if (key === 'allDay') out[key] = !!e.allDay;
    else if (key === 'alertMinutes') out[key] = Array.isArray(e.alertMinutes) ? e.alertMinutes : [];
    else if (key === 'notesDigest' || key === 'calendarId') out[key] = e[key];
    else out[key] = e[key] || null;
  }
  return out;
}

// ---------- styles ----------
const CSS = `
/* Neutral palette: the Hermes theme mixes its blue into every surface, text and stroke color; Almanac stays gray. */
.alm{--ui-bg-primary:#ffffff;--ui-bg-secondary:#f5f5f7;--ui-bg-tertiary:#ececee;--ui-bg-quaternary:#e3e3e6;--ui-text-primary:#1d1d1f;--ui-text-secondary:#5c5c61;--ui-text-tertiary:#8a8a8f;--ui-stroke-primary:#d2d2d6;--ui-stroke-secondary:#e2e2e5;--ui-stroke-tertiary:#ececee;background:var(--ui-bg-primary)}
:root.dark .alm,.dark .alm{--ui-bg-primary:#1c1c1e;--ui-bg-secondary:#242426;--ui-bg-tertiary:#2c2c2e;--ui-bg-quaternary:#3a3a3c;--ui-text-primary:#f2f2f4;--ui-text-secondary:#b0b0b5;--ui-text-tertiary:#808085;--ui-stroke-primary:#48484a;--ui-stroke-secondary:#363638;--ui-stroke-tertiary:#2c2c2e}
.alm{box-sizing:border-box;height:100%;width:100%;display:flex;flex-direction:column;min-height:0;color:var(--ui-text-primary);font-size:12px}
.alm *{box-sizing:border-box}
.alm-bar{display:flex;align-items:center;gap:6px;padding:8px 12px;flex-wrap:wrap;border-bottom:1px solid var(--ui-stroke-secondary)}
.alm-title{font-size:14px;font-weight:600;margin:0 8px 0 4px;white-space:nowrap}
.alm-spacer{flex:1}
.alm-seg{display:flex;border:1px solid var(--ui-stroke-secondary);border-radius:6px;overflow:hidden}
.alm-seg button{border:0;background:transparent;color:var(--ui-text-secondary);padding:4px 10px;cursor:pointer;font-size:12px}
.alm-seg button[aria-pressed=true]{background:var(--ui-bg-quaternary);color:var(--ui-text-primary);font-weight:600}
.alm-native{height:26px;border:1px solid var(--ui-stroke-secondary);border-radius:5px;background:var(--ui-bg-primary);color:var(--ui-text-primary);padding:0 6px;font-size:12px}
.alm-body{flex:1;min-height:0;display:flex;position:relative}
.alm-nav{width:228px;flex:none;border-right:1px solid var(--ui-stroke-secondary);overflow-y:auto;padding:10px 10px 16px;display:flex;flex-direction:column;gap:12px;background:var(--ui-bg-primary)}
.alm-nav.overlay{position:absolute;left:0;top:0;bottom:0;z-index:15;box-shadow:4px 0 16px rgba(0,0,0,.25)}
.alm-scrim{position:absolute;inset:0;z-index:14;background:rgba(0,0,0,.2)}
.alm-mini{display:grid;grid-template-columns:repeat(7,1fr);gap:1px;font-size:11px;text-align:center}
.alm-mini .h{color:var(--ui-text-secondary);padding:2px 0}
.alm-mini button{all:unset;cursor:pointer;padding:3px 0;border-radius:4px}
.alm-mini button:hover{background:var(--ui-bg-tertiary)}
.alm-mini button.out{opacity:.4}
.alm-mini button.vis{background:color-mix(in srgb,var(--ui-text-primary,#1d1d1f) 14%,transparent)}
.alm-mini button.today{color:var(--ui-text-primary,#1d1d1f);font-weight:700}
.alm-mhead{display:flex;align-items:center;gap:2px;font-weight:600;margin-bottom:4px}
.alm-mhead span{flex:1}
.alm-acct{display:flex;align-items:center;gap:6px;font-size:11px;font-weight:600;text-transform:uppercase;letter-spacing:.04em;color:var(--ui-text-secondary);margin:6px 0 2px}
.alm-acct span{flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.alm-acct button{all:unset;cursor:pointer;font-weight:500;text-transform:none;letter-spacing:0;color:var(--ui-text-primary,#1d1d1f)}
.alm-cal{display:flex;align-items:center;gap:7px;padding:3px 2px;cursor:pointer;border-radius:4px}
.alm-cal:hover{background:var(--ui-bg-tertiary)}
.alm-cal input{accent-color:var(--c);margin:0;width:14px;height:14px}
.alm-cal .n{flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.alm-cal .lock{opacity:.55;font-size:11px}
.alm-main{flex:1;min-width:0;min-height:0;display:flex;flex-direction:column}
.alm-scroll{flex:1;min-height:0;overflow:auto;position:relative}
.alm-grid{display:grid;position:relative}
.alm-corner,.alm-dayhead,.alm-allday-label,.alm-allday{position:sticky;z-index:3;background:var(--ui-bg-secondary,var(--ui-bg-primary))}
.alm-corner{left:0;top:0;z-index:5}
.alm-dayhead{top:0;padding:6px 4px;text-align:center;border-bottom:1px solid var(--ui-stroke-secondary);border-left:1px solid var(--ui-stroke-secondary);cursor:pointer}
.alm-dayhead .n{font-size:15px;padding:0 6px;border-radius:10px}
.alm-dayhead.today .n{background:var(--ui-text-primary,#1d1d1f);color:var(--ui-bg-primary,#fff);font-weight:700}
.alm-allday-label{left:0;z-index:5;color:var(--ui-text-tertiary);text-align:right;padding:3px 6px 0 0;font-size:10px;border-bottom:1px solid var(--ui-stroke-secondary)}
.alm-allday{padding:2px;display:flex;flex-direction:column;gap:2px;border-left:1px solid var(--ui-stroke-secondary);border-bottom:1px solid var(--ui-stroke-secondary)}
.alm-gutter{position:sticky;left:0;z-index:2;background:var(--ui-bg-secondary,var(--ui-bg-primary))}
.alm-hour{height:${HOUR}px;text-align:right;padding-right:6px;color:var(--ui-text-tertiary);font-size:10px;transform:translateY(-6px)}
.alm-col{position:relative;border-left:1px solid var(--ui-stroke-secondary);background-image:repeating-linear-gradient(to bottom,var(--ui-stroke-secondary) 0 1px,transparent 1px ${HOUR}px)}
.alm-col.today{background-color:color-mix(in srgb,var(--ui-text-primary,#1d1d1f) 5%,transparent)}
.alm-ev{position:absolute;border-radius:4px;padding:2px 4px 2px 6px;overflow:hidden;cursor:grab;user-select:none;touch-action:none;border-left:3px solid var(--c);background:color-mix(in srgb,var(--c) 24%,var(--ui-bg-primary));line-height:1.25}
.alm-ev.ro{cursor:pointer;opacity:.9}
.alm-ev.sel{outline:2px solid var(--c)}
.alm-ev.drag{opacity:.85;box-shadow:0 4px 12px rgba(0,0,0,.3);z-index:10;cursor:grabbing}
.alm-ev .t{font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.alm-ev .s{opacity:.8;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.alm-handle{position:absolute;left:0;right:0;bottom:0;height:10px;cursor:ns-resize;display:flex;align-items:flex-end;justify-content:center;padding-bottom:2px}
.alm-handle i{display:block;width:24px;height:3px;border-radius:2px;background:currentColor;opacity:0}
.alm-ev:hover .alm-handle i,.alm-ev.drag .alm-handle i{opacity:.5}
.alm-chip{display:flex;align-items:center;gap:4px;border-radius:4px;padding:1px 4px;border-left:3px solid var(--c);background:color-mix(in srgb,var(--c) 20%,var(--ui-bg-primary));cursor:pointer;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;min-height:18px}
.alm-chip.rem{background:var(--ui-bg-primary);border:1px solid color-mix(in srgb,var(--c) 50%,transparent);border-left:3px solid var(--c)}
.alm-chip .ov{color:#ef4444}
.alm-check{width:13px;height:13px;border-radius:50%;border:1.5px solid var(--c);flex:none;cursor:pointer;background:transparent;padding:0}
.alm-now{position:absolute;left:0;right:0;height:0;border-top:2px solid #ef4444;z-index:4;pointer-events:none}
.alm-month{flex:1;min-height:0;display:grid;grid-template-columns:repeat(7,minmax(0,1fr));grid-template-rows:auto repeat(6,minmax(0,1fr))}
.alm-mhead{text-align:center;padding:4px;color:var(--ui-text-secondary);font-weight:600;border-bottom:1px solid var(--ui-stroke-secondary)}
.alm-mcell{border-right:1px solid var(--ui-stroke-secondary);border-bottom:1px solid var(--ui-stroke-secondary);padding:3px;display:flex;flex-direction:column;gap:2px;min-height:0;overflow:hidden}
.alm-mcell.out .alm-mnum{opacity:.45}
.alm-mnum{font-weight:600;font-size:12px;align-self:flex-start;padding:0 5px;border-radius:9px;cursor:pointer}
.alm-mcell.today .alm-mnum{background:var(--ui-text-primary,#1d1d1f);color:var(--ui-bg-primary,#fff)}
.alm-more{color:var(--ui-text-primary,#1d1d1f);cursor:pointer;font-weight:600;background:none;border:0;text-align:left;padding:0 2px;font-size:11px}
.alm-side{width:310px;flex:none;border-left:1px solid var(--ui-stroke-secondary);overflow:auto;padding:12px;display:flex;flex-direction:column;gap:8px}
.alm-side h2{margin:0;font-size:15px;font-weight:600;overflow-wrap:anywhere}
.alm-row{display:flex;gap:6px;align-items:flex-start;color:var(--ui-text-secondary);overflow-wrap:anywhere}
.alm-dot{width:9px;height:9px;border-radius:50%;flex:none;margin-top:3px;background:var(--c)}
.alm-notes{white-space:pre-wrap;overflow-wrap:anywhere;color:var(--ui-text-secondary);max-height:160px;overflow:auto}
.alm-files{display:flex;flex-direction:column;gap:4px}
.alm-file{display:grid;grid-template-columns:minmax(0,1fr) auto auto;gap:4px;align-items:center;padding:4px 6px;border:1px solid var(--ui-stroke-secondary);border-radius:5px}
.alm-file span{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.alm-drop{border:1px dashed var(--ui-stroke-secondary);border-radius:6px;padding:10px;text-align:center;color:var(--ui-text-tertiary)}
.alm-drop.on{border-color:var(--ui-text-primary,#1d1d1f);color:var(--ui-text-primary)}
.alm-err{color:#ef4444}
.alm-conflict{border:1px solid #f59e0b;background:rgba(245,158,11,.12);border-radius:6px;padding:8px 10px;line-height:1.4}
.alm-form{display:flex;flex-direction:column;gap:8px}
.alm-form label{display:flex;flex-direction:column;gap:3px;color:var(--ui-text-secondary);font-size:12px}
.alm-form .inline{flex-direction:row;align-items:center;gap:6px}
.alm-two{display:grid;grid-template-columns:1fr 1fr;gap:8px}
.alm-list{flex:1;min-height:0;overflow:auto;padding:4px 0 16px}
.alm-lday{position:sticky;top:0;z-index:2;background:var(--ui-bg-secondary,var(--ui-bg-primary));padding:10px 14px 4px;font-weight:600;font-size:13px}
.alm-lday.today{color:var(--ui-text-primary,#1d1d1f)}
.alm-lday small{font-weight:400;color:var(--ui-text-secondary);margin-left:8px}
.alm-lrow{display:grid;grid-template-columns:96px 4px minmax(0,1fr);gap:10px;padding:5px 14px;cursor:pointer;align-items:start}
.alm-lrow:hover{background:var(--ui-bg-quaternary)}
.alm-lrow .tm{text-align:right;color:var(--ui-text-secondary);font-variant-numeric:tabular-nums}
.alm-lrow .bar{width:4px;min-height:28px;border-radius:2px;background:var(--c)}
.alm-lrow .ti{font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.alm-lrow .sub{color:var(--ui-text-secondary);font-size:11px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.alm-zone{display:inline-block;margin-left:6px;padding:0 5px;border-radius:8px;background:var(--ui-bg-quaternary);color:var(--ui-text-secondary);font-size:10px;font-weight:400}
.alm-search{width:180px}
.alm-sect{padding:12px 14px 2px;font-weight:600;color:var(--ui-text-secondary)}
.alm-toast{position:absolute;bottom:12px;left:50%;transform:translateX(-50%);background:var(--ui-bg-quaternary);padding:6px 12px;border-radius:6px;z-index:20;max-width:80%}
`;

// ---------- small pieces ----------
function Seg({ value, onChange, items }) {
  return jsx('div', { className: 'alm-seg', role: 'group', children: items.map(([v, label]) =>
    jsx('button', { type: 'button', 'aria-pressed': value === v, onClick: () => onChange(v), children: label }, v)) });
}

function ReminderChip({ p, onComplete }) {
  const c = p.r.color || '#f59e0b';
  return jsxs('div', { className: 'alm-chip rem', style: { '--c': c }, title: `Reminder: ${p.r.title}`, children: [
    jsx('button', { type: 'button', className: 'alm-check', 'aria-label': `Complete ${p.r.title}`, onClick: ev => { ev.stopPropagation(); onComplete(p.r); } }),
    jsx('span', { className: p.overdue ? 'ov' : '', children: p.r.title }),
    p.overdue && jsx('span', { style: { opacity: .7 }, children: 'overdue' }),
  ] });
}

// ---------- time grid (Day / Week / Days) ----------
function TimeGrid({ days, events, reminders, selected, onSelect, onNew, onMove, onResize, onComplete, onOpenDay }) {
  const scrollRef = React.useRef(null);
  const [drag, setDragState] = React.useState(null); // {e, mode, x0, y0, dx, dy, colW, moved}
  const dragRef = React.useRef(null);                 // source of truth between renders (fast drags)
  const setDrag = d => { dragRef.current = d; setDragState(d); };
  const now = new Date();
  React.useEffect(() => { if (scrollRef.current) scrollRef.current.scrollTop = 7 * HOUR; }, []);
  React.useEffect(() => {
    if (!drag) return undefined;
    const key = ev => { if (ev.key === 'Escape') setDrag(null); };
    window.addEventListener('keydown', key);
    return () => window.removeEventListener('keydown', key);
  }, [drag ? drag.e.id + drag.e.occurrence : '']);

  const gutter = 52;
  const columns = `${gutter}px repeat(${days.length}, minmax(${MIN_COL}px, 1fr))`;
  const timed = events.filter(e => !e.allDay);
  const allDay = events.filter(e => e.allDay);

  function startDrag(ev, e, mode) {
    if (!e.editable || ev.button !== 0) return;
    ev.stopPropagation();
    const colEl = ev.currentTarget.closest('.alm-col');
    const colW = (colEl ? colEl.getBoundingClientRect().width : 0) || 100;
    ev.currentTarget.setPointerCapture?.(ev.pointerId);
    setDrag({ e, mode, x0: ev.clientX, y0: ev.clientY, dx: 0, dy: 0, colW, moved: false });
  }
  function moveDrag(ev) {
    const d = dragRef.current;
    if (!d) return;
    const dx = ev.clientX - d.x0, dy = ev.clientY - d.y0;
    setDrag({ ...d, dx, dy, moved: d.moved || Math.abs(dx) > 3 || Math.abs(dy) > 3 });
  }
  function endDrag(ev, e) {
    const d = dragRef.current;
    setDrag(null);
    if (!d) { onSelect(e); return; }
    // Final position from the release itself, so a fast drag isn't cut short by a pending render.
    const dx = ev.clientX - d.x0, dy = ev.clientY - d.y0;
    if (!(d.moved || Math.abs(dx) > 3 || Math.abs(dy) > 3)) { onSelect(e); return; }
    const minutes = snapMinutes(dy / HOUR * 60);
    if (d.mode === 'resize') { if (minutes) onResize(e, minutes); return; }
    const dayShift = Math.round(dx / d.colW);
    if (minutes || dayShift) onMove(e, minutes, dayShift);
  }

  function preview(e, start, end) {
    if (!drag || drag.e !== e) return { start, end };
    const m = snapMinutes(drag.dy / HOUR * 60);
    // Shrinking stops at 15 minutes and never lengthens an event that is already shorter.
    if (drag.mode === 'resize') return { start, end: new Date(Math.max(end.getTime() + m * 60000, Math.min(start.getTime() + 15 * 60000, end.getTime()))) };
    return { start: addMinutes(start, m), end: addMinutes(end, m) };
  }

  const cells = [jsx('div', { className: 'alm-corner', style: { gridColumn: 1, gridRow: 1 } }, 'corner')];
  days.forEach((d, i) => cells.push(jsx('div', {
    className: `alm-dayhead${sameDay(d, now) ? ' today' : ''}`, style: { gridColumn: i + 2, gridRow: 1 }, onDoubleClick: () => onOpenDay(d),
    title: 'Double-click to open this day', children: [d.toLocaleDateString([], { weekday: 'short' }), ' ', jsx('span', { className: 'n', children: d.getDate() })] }, `h${i}`)));
  cells.push(jsx('div', { className: 'alm-allday-label', style: { gridColumn: 1, gridRow: 2, top: 34 }, children: 'all-day' }, 'adl'));
  days.forEach((d, i) => {
    const next = addDays(d, 1);
    const items = allDay.filter(e => onDay(e, d));
    const rems = reminders.filter(p => !p.timed && sameDay(p.day, d));
    cells.push(jsx('div', { className: 'alm-allday', style: { gridColumn: i + 2, gridRow: 2, top: 34 }, children: [
      ...items.map(e => jsx('div', { className: 'alm-chip', style: { '--c': e.color }, title: e.title, onClick: () => onSelect(e), children: e.title }, e.id + e.occurrence)),
      ...rems.map(p => jsx(ReminderChip, { p, onComplete }, p.r.id)),
    ] }, `ad${i}`));
  });
  cells.push(jsx('div', { className: 'alm-gutter', style: { gridColumn: 1, gridRow: 3 }, children:
    Array.from({ length: 24 }, (_, h) => jsx('div', { className: 'alm-hour', children: h ? new Date(2000, 0, 1, h).toLocaleTimeString([], { hour: 'numeric' }) : '' }, h)) }, 'gutter'));
  days.forEach((d, i) => {
    const dayEnd = addDays(d, 1);
    const evs = timed.filter(e => evStart(e) < dayEnd && evEnd(e) > d);
    const rems = reminders.filter(p => p.timed && sameDay(p.day, d));
    const spans = [
      ...evs.map(e => { const s = minuteOfDay(evStart(e), d), en = minuteOfDay(evEnd(e), d); return { start: s, end: Math.max(en, s + 20) }; }),
      ...rems.map(p => ({ start: Math.min(p.minute, 1410), end: Math.min(p.minute, 1410) + 30 })),
    ];
    const lay = layoutColumns(spans);
    const children = [];
    evs.forEach((e, k) => {
      const s0 = evStart(e), e0 = evEnd(e);
      const { start, end } = preview(e, s0, e0);
      const top = minuteOfDay(start, d) / 60 * HOUR;
      const height = Math.max((minuteOfDay(end, d) - minuteOfDay(start, d)) / 60 * HOUR - 2, 16);
      const w = 100 / lay[k].count;
      const dragging = drag && drag.e === e;
      const shiftX = dragging && drag.mode === 'move' ? Math.round(drag.dx / drag.colW) * drag.colW : 0;
      const continues = e0 > dayEnd;
      children.push(jsxs('div', {
        className: `alm-ev${e.editable ? '' : ' ro'}${selected && selected.id === e.id && selected.occurrence === e.occurrence ? ' sel' : ''}${dragging ? ' drag' : ''}`,
        style: { '--c': e.color, top, height, left: `calc(${lay[k].column * w}% + 2px)`, width: `calc(${w}% - 4px)`, transform: shiftX ? `translateX(${shiftX}px)` : undefined },
        title: e.editable ? `${e.title}\nDrag to move · drag the bottom edge to change the end` : `${e.title} (read-only calendar)`,
        onPointerDown: ev => startDrag(ev, e, 'move'), onPointerMove: moveDrag, onPointerUp: ev => endDrag(ev, e),
        onPointerCancel: () => setDrag(null),
        children: [
          jsx('div', { className: 't', children: e.title || 'Untitled' }),
          height > 26 && jsx('div', { className: 's', children: `${fmtTime(start)} – ${fmtTime(end)}${e.location ? ` · ${e.location}` : ''}` }),
          e.attachments > 0 && height > 40 && jsx('div', { className: 's', children: jsx(Codicon, { name: 'paperclip' }) }),
          e.editable && !continues && jsx('div', { className: 'alm-handle', 'aria-label': `Resize ${e.title}`,
            onPointerDown: ev => startDrag(ev, e, 'resize'), children: jsx('i', {}) }),
        ] }, e.id + e.occurrence));
    });
    rems.forEach((p, k) => {
      const l = lay[evs.length + k], w = 100 / l.count;
      children.push(jsx('div', { style: { position: 'absolute', top: Math.min(p.minute, 1410) / 60 * HOUR, height: HOUR / 2 - 2, left: `calc(${l.column * w}% + 2px)`, width: `calc(${w}% - 4px)` },
        children: jsx(ReminderChip, { p, onComplete }) }, p.r.id));
    });
    if (sameDay(d, now)) children.push(jsx('div', { className: 'alm-now', style: { top: minuteOfDay(now, d) / 60 * HOUR } }, 'now'));
    cells.push(jsx('div', { className: `alm-col${sameDay(d, now) ? ' today' : ''}`, style: { gridColumn: i + 2, gridRow: 3, height: 24 * HOUR },
      onDoubleClick: ev => { if (ev.target !== ev.currentTarget) return; const y = ev.nativeEvent.offsetY; onNew(atMinute(d, snapMinutes(y / HOUR * 60 - 30))); },
      children }, `c${i}`));
  });
  return jsx('div', { className: 'alm-scroll', ref: scrollRef, children: jsx('div', { className: 'alm-grid', style: { gridTemplateColumns: columns }, children: cells }) });
}

// ---------- month ----------
function MonthGrid({ anchor, days, events, reminders, onSelect, onOpenDay, onNew, onComplete }) {
  const now = new Date();
  const heads = days.slice(0, 7).map((d, i) => jsx('div', { className: 'alm-mhead', children: d.toLocaleDateString([], { weekday: 'short' }) }, `mh${i}`));
  const cells = days.map((d, i) => {
    const next = addDays(d, 1);
    const evs = events.filter(e => onDay(e, d));
    const rems = reminders.filter(p => sameDay(p.day, d));
    const max = 4, total = evs.length + rems.length, shown = total > max ? max - 1 : total;
    return jsxs('div', { className: `alm-mcell${d.getMonth() !== anchor.getMonth() ? ' out' : ''}${sameDay(d, now) ? ' today' : ''}`,
      onDoubleClick: ev => { if (ev.target === ev.currentTarget) { const s = new Date(d); s.setHours(9); onNew(s); } },
      children: [
        jsx('span', { className: 'alm-mnum', onClick: () => onOpenDay(d), title: 'Open this day', children: d.getDate() }),
        ...evs.slice(0, shown).map(e => jsx('div', { className: 'alm-chip', style: { '--c': e.color }, onClick: () => onSelect(e), title: e.title,
          children: `${e.allDay ? '' : fmtTime(evStart(e)) + ' '}${e.title}` }, e.id + e.occurrence)),
        ...rems.slice(0, Math.max(0, shown - evs.length)).map(p => jsx(ReminderChip, { p, onComplete }, p.r.id)),
        total > shown && jsx('button', { type: 'button', className: 'alm-more', onClick: () => onOpenDay(d), children: `+${total - shown} more` }),
      ] }, `m${i}`);
  });
  return jsx('div', { className: 'alm-month', children: [...heads, ...cells] });
}

// ---------- travel (on demand, in details) ----------
export const TRAVEL_STALE_MS = 10 * 60000;
const TRANSPORT_WORD = { driving: 'driving', transit: 'by transit', walking: 'walking' };
/** Whether the details offer a travel check: timed events with a place. The Mac decides the rest (online, settings). */
export const travelEligible = e => !!e && !e.allDay && !!String(e.location || '').trim();
/** "27 min driving from home" — never an address: the origin is "home", a previous event's title, or a fixed time. */
export function travelSummary(t) {
  if (t.origin === 'fixed') return `${t.minutes} min (fixed travel time)`;
  const from = t.origin === 'home' ? 'from home' : `from “${t.originLabel || 'previous event'}”`;
  return `${t.minutes} min ${TRANSPORT_WORD[t.transport] || t.transport} ${from} · Apple Maps`;
}
/** Why a shown result can no longer be trusted: the event moved since the check, or the check is old. */
export function travelStaleness(result, event, now = Date.now()) {
  if (+new Date(result.event.start) !== +new Date(event.start)) return 'changed';
  if (now - result.at > TRAVEL_STALE_MS) return 'old';
  return '';
}

function Travel({ ctx, event }) {
  const key = `${event.id}|${event.occurrence}`;
  const [state, setState] = React.useState(null);   // {key, status: 'loading'|'done'|'error', data?, error?, at?}
  const seq = React.useRef(0);
  const cur = state && state.key === key ? state : null;   // a result for another event is never shown
  async function check() {
    const mine = ++seq.current;
    setState({ key, status: 'loading' });
    try {
      const data = await ctx.rest(`/cal/travel?${q(refOf(event))}`, { timeoutMs: 45000 });
      if (!data || !data.event || data.event.id !== event.id || data.event.occurrence !== event.occurrence) throw new Error('Almanac returned travel for a different event.');
      if (seq.current === mine) setState({ key, status: 'done', data, at: Date.now() });
    } catch (e) {
      if (seq.current === mine) setState({ key, status: 'error', error: e });
    }
  }
  const again = label => jsx(Button, { size: 'xs', variant: 'ghost', onClick: check, children: label });
  let body;
  if (!cur) {
    body = jsxs('div', { className: 'alm-row', children: [jsx(Codicon, { name: 'watch' }), jsx('span', { style: { flex: 1 }, children: 'Travel time' }),
      jsx(Button, { size: 'xs', variant: 'outline', onClick: check, children: 'Check travel time' })] });
  } else if (cur.status === 'loading') {
    body = jsxs('div', { className: 'alm-row', children: [jsx(Codicon, { name: 'watch' }), jsx(GlyphSpinner, { ariaLabel: 'Checking Apple Maps…' })] });
  } else if (cur.status === 'error') {
    body = jsxs('div', { className: 'alm-row', children: [jsx(Codicon, { name: 'watch' }),
      jsx('span', { className: 'alm-err', style: { flex: 1 }, children: `Couldn't check travel time: ${errorText(cur.error)}` }), again('Try again')] });
  } else if (!cur.data.travel) {
    body = jsxs('div', { className: 'alm-row', children: [jsx(Codicon, { name: 'watch' }),
      jsx('span', { style: { flex: 1 }, children: cur.data.message || 'Travel time isn’t available for this event.' }),
      cur.data.reason === 'timeout' || cur.data.reason === 'eta_error' ? again('Try again') : null] });
  } else {
    const t = cur.data.travel, stale = travelStaleness({ ...cur.data, at: cur.at }, event);
    const depart = new Date(t.departBy), checked = `Checked ${fmtTime(new Date(cur.at))}`;
    body = stale === 'changed'
      ? jsxs('div', { className: 'alm-row', children: [jsx(Codicon, { name: 'watch' }),
        jsx('span', { style: { flex: 1 }, children: 'The event’s time changed, so this travel check no longer applies.' }), again('Check again')] })
      : jsxs('div', { className: 'alm-row', children: [jsx(Codicon, { name: 'watch' }), jsxs('div', { style: { flex: 1, minWidth: 0 }, children: [
        jsx('div', { style: { color: 'var(--ui-text-primary)', fontWeight: 600 }, children: `Leave by ${fmtTime(depart)}${depart < new Date() ? ' (passed)' : ''}` }),
        jsx('div', { children: travelSummary(t) }),
        jsx('small', { style: { color: 'var(--ui-text-tertiary)' }, children: stale === 'old' ? `${checked} · may be out of date` : checked })] }),
        again('Check again')] });
  }
  return jsx('div', { 'data-testid': 'travel', 'aria-live': 'polite', children: body });
}

// ---------- details ----------
function Details({ ctx, event, onClose, onEdit, onDelete, confirm, toast }) {
  const client = useQueryClient();
  const params = q(refOf(event));
  const files = useQuery({ ...quiet, queryKey: [ID, 'files', event.id, event.occurrence], queryFn: () => ctx.rest(`/cal/attachments?${params}`, { timeoutMs: BRIDGE_TIMEOUT_MS }) });
  const [busy, setBusy] = React.useState('');
  const [over, setOver] = React.useState(false);
  const inputRef = React.useRef(null);
  const refresh = () => { client.invalidateQueries({ queryKey: [ID, 'files', event.id, event.occurrence] }); client.invalidateQueries({ queryKey: [ID, 'events'] }); };

  async function upload(list) {
    const arr = Array.from(list || []);
    for (const f of arr) {
      if (f.size > 25 * 1024 * 1024) { toast(`${f.name} is larger than 25 MB.`); continue; }
      setBusy(`Uploading ${f.name}…`);
      try {
        await ctx.rest(`/cal/attachments/upload?${params}`, { method: 'POST', timeoutMs: 120000,
          upload: { filename: f.name, contentType: f.type || 'application/octet-stream', bytes: await f.arrayBuffer() } });
        toast(`Attached ${f.name}`);
      } catch (e) { toast(`Couldn't attach ${f.name}: ${errorText(e)}`); }
    }
    setBusy(''); refresh();
  }
  async function download(a) {
    setBusy(`Downloading ${a.fileName}…`);
    try {
      const r = await ctx.rest(`/cal/attachments/download?${params}&attachment=${encodeURIComponent(a.id)}`, { timeoutMs: 120000 });
      const bytes = Uint8Array.from(atob(r.base64), ch => ch.charCodeAt(0));
      const url = URL.createObjectURL(new Blob([bytes], { type: r.contentType }));
      const link = document.createElement('a'); link.href = url; link.download = r.fileName; document.body.appendChild(link); link.click(); link.remove();
      setTimeout(() => URL.revokeObjectURL(url), 30000);
    } catch (e) { toast(`Couldn't download: ${errorText(e)}`); }
    setBusy('');
  }
  const start = evStart(event), end = evEnd(event);
  return jsxs('aside', { className: 'alm-side', 'aria-label': 'Event details',
    onDragOver: ev => { if (event.editable) { ev.preventDefault(); setOver(true); } }, onDragLeave: () => setOver(false),
    onDrop: ev => { ev.preventDefault(); setOver(false); if (event.editable) upload(ev.dataTransfer.files); },
    children: [
      jsxs('div', { style: { display: 'flex', alignItems: 'flex-start', gap: 6 }, children: [
        jsx('h2', { style: { flex: 1 }, children: event.title || 'Untitled' }),
        jsx(Button, { variant: 'ghost', size: 'xs', onClick: onClose, 'aria-label': 'Close details', children: jsx(Codicon, { name: 'close' }) })] }),
      jsxs('div', { className: 'alm-row', children: [jsx(Codicon, { name: 'clock' }), event.allDay ? allDayText(event) : `${fmtDay(start)}, ${fmtTime(start)} – ${sameDay(start, end) ? '' : fmtDay(end) + ', '}${fmtTime(end)}`] }),
      !event.allDay && needsZoneLabel(event.timeZone, start) && jsxs('div', { className: 'alm-row', 'data-testid': 'zone-line', children: [jsx(Codicon, { name: 'globe' }), zoneRange(event)] }),
      jsxs('div', { className: 'alm-row', children: [jsx('span', { className: 'alm-dot', style: { '--c': event.color } }), `${event.calendar}${event.account ? ` · ${event.account}` : ''}${event.editable ? '' : ' (read-only)'}`] }),
      event.recurring && jsxs('div', { className: 'alm-row', children: [jsx(Codicon, { name: 'sync' }), 'Repeats'] }),
      event.location && jsxs('div', { className: 'alm-row', children: [jsx(Codicon, { name: 'location' }), event.location] }),
      travelEligible(event) && jsx(Travel, { ctx, event }),
      Separator && jsx(Separator, {}),
      jsxs('div', { style: { display: 'flex', alignItems: 'center', gap: 6 }, children: [
        jsx('strong', { style: { flex: 1 }, children: 'Attachments' }),
        event.editable && jsx(Button, { size: 'xs', variant: 'outline', onClick: () => inputRef.current?.click(), children: 'Add File…' }),
        jsx('input', { ref: inputRef, type: 'file', multiple: true, hidden: true, onChange: ev => { upload(ev.target.files); ev.target.value = ''; } })] }),
      files.isLoading && jsx(GlyphSpinner, { ariaLabel: 'Loading attachments' }),
      files.isError && jsx('div', { className: 'alm-err', children: errorText(files.error) }),
      jsx('div', { className: 'alm-files', children: (files.data?.attachments || []).map(a => jsxs('div', { className: 'alm-file', children: [
        jsx('span', { title: a.fileName, children: `${a.fileName} · ${Math.max(1, Math.round(a.bytes / 1024))} KB` }),
        jsx(Button, { size: 'xs', variant: 'ghost', title: 'Download', onClick: () => download(a), children: jsx(Codicon, { name: 'cloud-download' }) }),
        event.editable && jsx(Button, { size: 'xs', variant: 'ghost', title: 'Remove', onClick: () => confirm({
          title: `Remove ${a.fileName}?`, description: `It is removed from “${event.title}” and Almanac's copy on the Mac is deleted.`, label: 'Remove', destructive: true,
          run: async () => { await ctx.rest('/cal/attachments/remove', { method: 'POST', body: { event: refOf(event), attachmentId: a.id }, timeoutMs: BRIDGE_TIMEOUT_MS }); refresh(); },
        }), children: jsx(Codicon, { name: 'trash' }) }),
      ] }, a.id)) }),
      event.editable && jsx('div', { className: `alm-drop${over ? ' on' : ''}`, children: busy || 'Drop files here to attach (25 MB max). Stored on this Mac. Authenticated remote Hermes panel users can download the full file.' }),
      !event.editable && busy && jsx('div', { children: busy }),
      event.detailState && jsx('div', { role: 'status', children: event.detailState === 'loading' ? 'Loading event details…' : 'Could not load details. Select the event again to retry.' }),
      previewOnly(event) && jsx('small', { children: 'Notes preview · Open Calendar on your Mac for the full text.' }),
      event.notes && jsx('div', { className: 'alm-notes', children: event.notes }),
      event.url && jsx('a', { href: event.url, target: '_blank', rel: 'noreferrer', style: { overflowWrap: 'anywhere' }, children: event.url }),
      event.attendees && event.attendees.length > 0 && jsxs('div', { className: 'alm-row', children: [jsx(Codicon, { name: 'person' }), event.attendees.join(', ')] }),
      jsx('div', { className: 'alm-spacer' }),
      event.editable && jsxs('div', { style: { display: 'flex', gap: 6 }, children: [
        jsx(Button, { size: 'sm', disabled: !!event.detailState, onClick: onEdit, children: 'Edit' }),
        jsx('div', { className: 'alm-spacer' }),
        jsx(Button, { size: 'sm', variant: 'destructive', onClick: onDelete, children: 'Delete' })] }),
    ] });
}

// ---------- list + search (FEATURES-3 §7, §1) ----------
function ListRow({ e, day, withDate, onSelect, onOpenDay }) {
  const s = evStart(e), en = evEnd(e);
  const time = withDate ? `${fmtDay(s)}${e.allDay ? '' : `\n${fmtTime(s)}`}` : timeLabel(e, day);
  const showEnd = !withDate && !e.allDay && s >= startOfDay(day);
  return jsxs('div', { className: 'alm-lrow', role: 'button', tabIndex: 0, 'data-testid': 'list-row', style: { '--c': e.color },
    onClick: () => onSelect(e), onDoubleClick: () => onOpenDay(startOfDay(s)), onKeyDown: ev => { if (ev.key === 'Enter') onSelect(e); },
    children: [
      jsxs('div', { className: 'tm', style: { whiteSpace: 'pre-line' }, children: [time, showEnd && jsx('div', { style: { opacity: 0.7, fontSize: 11 }, children: fmtTime(en) })] }),
      jsx('div', { className: 'bar' }),
      jsxs('div', { style: { minWidth: 0 }, children: [
        jsxs('div', { className: 'ti', children: [e.title || 'Untitled', !e.allDay && needsZoneLabel(e.timeZone, s) && jsx('span', { className: 'alm-zone', children: zoneRange(e) }),
          !e.editable && jsx('span', { className: 'alm-zone', children: 'read-only' })] }),
        jsx('div', { className: 'sub', children: [e.location, e.calendar].filter(Boolean).join(' · ') })] }),
    ] });
}

function ListView({ from, span, events, reminders, onSelect, onOpenDay, onComplete, onMore }) {
  const days = agendaDays(events, reminders, from, span);
  return jsxs('div', { className: 'alm-list', 'data-testid': 'list-view', children: [
    days.length === 0 && jsx('div', { style: { padding: 20, color: 'var(--ui-text-secondary)' }, children: `Nothing scheduled in the next ${span} days.` }),
    ...days.map(d => jsxs(React.Fragment, { children: [
      jsxs('div', { className: `alm-lday${sameDay(d.day, new Date()) ? ' today' : ''}`, children: [agendaHeading(d.day),
        agendaHeading(d.day) !== d.day.toLocaleDateString([], { weekday: 'long', month: 'long', day: 'numeric' }) &&
          jsx('small', { children: d.day.toLocaleDateString([], { weekday: 'long', month: 'long', day: 'numeric' }) })] }),
      ...d.events.map(e => jsx(ListRow, { e, day: d.day, onSelect, onOpenDay }, `${e.id}|${e.occurrence}`)),
      ...d.reminders.map(r => jsxs('div', { className: 'alm-lrow', style: { '--c': r.color || '#f59e0b' }, children: [
        jsx('div', { className: 'tm', children: r.dueHasTime ? fmtTime(new Date(r.due)) : '' }),
        jsx('button', { className: 'alm-check', 'aria-label': `Complete ${r.title}`, onClick: () => onComplete(r) }),
        jsx('div', { className: 'ti', style: { fontWeight: 400 }, children: r.title })] }, `r${r.id}`)),
    ] }, String(+d.day))),
    span < LIST_MAX && jsx('div', { style: { padding: 14 }, children: jsx(Button, { size: 'xs', variant: 'outline', onClick: onMore, children: `Show ${Math.min(LIST_SPAN, LIST_MAX - span)} more days` }) }),
  ] });
}

function SearchResults({ ctx, text, hidden, onSelect, onOpenDay }) {
  const r = useQuery({ ...quiet, queryKey: [ID, 'search', text], queryFn: () => ctx.rest(`/cal/search?${q({ query: text })}`, { timeoutMs: 60000 }) });
  if (r.isLoading) return jsx('div', { style: { padding: 20 }, children: jsx(GlyphSpinner, { ariaLabel: 'Searching' }) });
  if (r.isError) return jsx(ErrorState, { title: 'Search failed', description: errorText(r.error) });
  // Hidden calendars are left out here too; the totals then count only what's shown.
  const allUp = r.data?.upcoming || [], allPast = r.data?.past || [];
  const up = visibleEvents(allUp, hidden), past = visibleEvents(allPast, hidden);
  const hiddenCount = allUp.length - up.length + allPast.length - past.length;
  const sect = (label, list, total) => list.length > 0 && jsxs(React.Fragment, { children: [
    jsx('div', { className: 'alm-sect', children: `${label} · ${total}` }),
    ...list.map(e => jsx(ListRow, { e, day: new Date(e.start), withDate: true, onSelect, onOpenDay }, `${e.id}|${e.occurrence}`)),
    total > list.length && jsx('div', { className: 'alm-sect', style: { fontWeight: 400 }, children: `Showing the first ${list.length}. Add words to narrow it down.` })] });
  return jsxs('div', { className: 'alm-list', 'data-testid': 'search-results', children: [
    up.length + past.length === 0 && jsx('div', { style: { padding: 20, color: 'var(--ui-text-secondary)' }, children:
      `No results for “${text}”. Searches titles, places, notes, people and calendar names, a year back and two years ahead. Use "quotes" for an exact phrase.` }),
    sect('Upcoming', up, hiddenCount ? up.length : (r.data?.totalUpcoming ?? up.length)),
    sect('Past', past, hiddenCount ? past.length : (r.data?.totalPast ?? past.length)),
    hiddenCount > 0 && jsx('div', { className: 'alm-sect', style: { fontWeight: 400 }, children: `${hiddenCount} more in hidden calendars.` }),
  ] });
}

// ---------- editor ----------
// The Mac returns at most 2,000 Swift Characters of notes and flags longer ones (older bridges don't flag them;
// even an exact-length result may be a prefix). Never write that preview back; the Mac refuses it too.
function previewOnly(event) {
  return event?.notesTruncated === true || (event?.notes?.length ?? 0) >= 2000;
}

function Editor({ draft, calendars, onCancel, onSave, uncertain }) {
  const [f, setF] = React.useState(draft);
  const [err, setErr] = React.useState('');
  const [conflict, setConflict] = React.useState('');
  const [saving, setSaving] = React.useState(false);
  const preview = previewOnly(f.original);
  const set = (k, v) => setF(x => ({ ...x, [k]: v }));
  const writable = (calendars || []).filter(c => c.writable);
  async function save() {
    if (!f.title.trim()) { setErr('Add a title.'); return; }
    const s = new Date(f.start), e = new Date(f.end);
    if (Number.isNaN(s.getTime()) || Number.isNaN(e.getTime())) { setErr('Check the start and end.'); return; }
    if (e < s) { setErr('The end is before the start.'); return; }
    setSaving(true); setErr('');
    // A conflict is shown, never retried; the draft stays as typed.
    try { await onSave(f); } catch (x) { if (errorCode(x) === 'changed') setConflict(errorText(x)); else setErr(errorText(x)); setSaving(false); }
  }
  return jsx(Dialog, { open: true, onOpenChange: o => { if (!o) onCancel(f); }, children: jsxs(DialogContent, { children: [
    jsx(DialogHeader, { children: jsx(DialogTitle, { children: f.original ? 'Edit event' : 'New event' }) }),
    jsxs('div', { className: 'alm-form', children: [
      jsxs('label', { children: ['Title', jsx(Input, { value: f.title, autoFocus: true, onChange: ev => set('title', ev.target.value) })] }),
      jsxs('label', { className: 'inline', children: [jsx('input', { type: 'checkbox', checked: f.allDay, onChange: ev => set('allDay', ev.target.checked) }), 'All day'] }),
      jsxs('div', { className: 'alm-two', children: [
        jsxs('label', { children: ['Starts', jsx('input', { className: 'alm-native', type: f.allDay ? 'date' : 'datetime-local', value: f.allDay ? f.start.slice(0, 10) : f.start,
          onChange: ev => { const v = ev.target.value; setF(x => withStart(x, v)); } })] }),
        jsxs('label', { children: ['Ends', jsx('input', { className: 'alm-native', type: f.allDay ? 'date' : 'datetime-local', value: f.allDay ? f.end.slice(0, 10) : f.end,
          onChange: ev => set('end', f.allDay ? `${ev.target.value}T00:00` : ev.target.value) })] })] }),
      !f.allDay && jsxs('label', { children: ['Time zone', jsx('select', { className: 'alm-native', 'aria-label': 'Time zone', value: f.timeZone,
        onChange: ev => setF(x => ({ ...x, timeZone: ev.target.value, zoneChanged: true })), children: [
          jsx('option', { value: localZone(), children: `This computer (${zoneCity(localZone())})` }, 'here'),
          f.timeZone && f.timeZone !== localZone() && !COMMON_ZONES.some(([z]) => z === f.timeZone) && jsx('option', { value: f.timeZone, children: zoneCity(f.timeZone) }, 'cur'),
          jsx('option', { value: '', children: 'Floating (same clock time everywhere)' }, 'float'),
          ...COMMON_ZONES.filter(([z]) => z !== localZone()).map(([z, c]) => jsx('option', { value: z, children: c }, z))] })] }),
      jsxs('label', { children: ['Location', jsx(Input, { value: f.location, onChange: ev => set('location', ev.target.value) })] }),
      jsxs('div', { className: 'alm-two', children: [
        jsxs('label', { children: ['Calendar', jsx('select', { className: 'alm-native',
          'aria-label': 'Calendar', value: f.calendarId || '',
          // By id: several accounts can each have a calendar with the same name.
          onChange: ev => { const c = writable.find(x => x.id === ev.target.value); setF(x => ({ ...x, calendarId: c ? c.id : '', calendar: c ? c.title : '' })); },
          children: [
            !f.calendarId && jsx('option', { value: '', children: f.calendar ? `${f.calendar} (chosen on the Mac)` : 'Default calendar' }, ''),
            ...writable.map(c => jsx('option', { value: c.id, children: c.account ? `${c.title} (${c.account})` : c.title }, c.id))] })] }),
        jsxs('label', { children: ['Alert', jsx('select', { className: 'alm-native', value: f.alert, onChange: ev => set('alert', ev.target.value), children: [
          ['keep', f.original ? 'Keep current' : 'None'], ['none', 'None'], ['0', 'At start'], ['5', '5 min before'], ['10', '10 min before'], ['15', '15 min before'],
          ['30', '30 min before'], ['60', '1 hour before'], ['1440', '1 day before']].filter(([v]) => f.original || v !== 'none').map(([v, l]) => jsx('option', { value: v, children: l }, v)) })] })] }),
      !f.original && jsxs('label', { children: ['Repeat', jsx('select', { className: 'alm-native', value: f.recurrence, onChange: ev => set('recurrence', ev.target.value), children:
        [['', 'Never'], ['daily', 'Daily'], ['weekly', 'Weekly'], ['monthly', 'Monthly'], ['yearly', 'Yearly']].map(([v, l]) => jsx('option', { value: v, children: l }, v)) })] }),
      f.original && f.original.recurring && jsxs('label', { children: ['Apply to', jsx('select', { className: 'alm-native', value: f.scope, onChange: ev => set('scope', ev.target.value), children: [
        jsx('option', { value: 'occurrence', children: 'Only this occurrence' }, 'o'), jsx('option', { value: 'future', children: 'This and later occurrences' }, 'f')] })] }),
      jsxs('label', { children: [preview ? 'Notes preview' : 'Notes',
        jsx(Textarea, { value: f.notes, readOnly: preview, rows: 4, onChange: ev => set('notes', ev.target.value) }),
        preview && jsx('small', { children: 'These notes may be incomplete. Edit them in Calendar on your Mac.' })] }),
      conflict && jsxs('div', { className: 'alm-conflict', role: 'alert', 'data-testid': 'conflict', children: [
        jsx('strong', { children: 'Changed on another device' }), jsx('div', { children: conflict }),
        jsx('div', { children: 'Your edits are still here and were not saved. Copy what you need, then cancel and open the event again to see the latest version.' })] }),
      err && jsx('div', { className: 'alm-err', role: 'alert', children: err }),
    ] }),
    jsxs(DialogFooter, { children: [jsx(Button, { variant: 'ghost', onClick: () => onCancel(f), children: uncertain ? 'Keep draft and check calendar' : 'Cancel' }),
      jsx(Button, { disabled: saving || uncertain, onClick: save, children: saving ? 'Saving…' : f.original ? 'Save changes' : 'Add event' })] }),
  ] }) });
}

/** Editor change of the start: the end keeps the length (all-day: the number of days, whatever DST does in between). */
export function withStart(f, v) {
  if (f.allDay) {
    const n = parseDay(v), a = parseDay(f.start), b = parseDay(f.end);
    if (!n) return f;
    return { ...f, start: `${v.slice(0, 10)}T00:00`, end: `${dateOnly(addDays(n, a && b ? Math.max(0, dayDiff(a, b)) : 0))}T00:00` };
  }
  const dur = new Date(f.end) - new Date(f.start);
  return { ...f, start: v, end: inputValue(new Date(new Date(v).getTime() + (dur > 0 ? dur : 3600000))) };
}

export function draftFor(event, start, defaultCalendarId) {
  if (event) {
    const zone = event.allDay ? localZone() : (event.timeZone || '');
    // Zoned: that zone's clock. Floating: the Mac's clock. All-day: the Mac's days (end = last day).
    const shown = d => (zone && zone !== localZone() ? wallInZone(new Date(d), zone) : inputValue(new Date(d)));
    const span = event.allDay ? allDaySpan(event) : null;
    const startText = span ? `${dateOnly(span.first)}T00:00` : zone ? shown(event.start) : inputValue(evStart(event));
    const endText = span ? `${dateOnly(span.last)}T23:59` : zone ? shown(event.end) : inputValue(evEnd(event));
    return { original: event, title: event.title, allDay: event.allDay, start: startText, end: endText,
      location: event.location || '', notes: event.notes || '', calendar: event.calendar, calendarId: event.calendarId || '', alert: 'keep', recurrence: '', scope: 'occurrence',
      timeZone: zone, zoneChanged: false };
  }
  return { original: null, title: '', allDay: false, start: inputValue(start), end: inputValue(addMinutes(start, 60)), location: '', notes: '',
    calendar: '', calendarId: defaultCalendarId || '', alert: 'none', recurrence: '', scope: 'occurrence', timeZone: localZone(), zoneChanged: false };
}

/** Editor draft from template fields returned by the Mac (nothing saved yet). The template's calendar is kept by id;
 *  a name without an id is left for the Mac to resolve (it refuses a name shared by two calendars). */
export function draftFromTemplate(fields, defaultCalendarId) {
  const allDay = !!fields.allDay, zone = fields.timeZone || localZone();
  const val = v => (allDay ? `${String(v).slice(0, 10)}T00:00` : (zone !== localZone() ? wallInZone(new Date(v), zone) : inputValue(new Date(v))));
  const end = fields.end ? val(fields.end) : val(fields.start);   // all-day: the Mac sends the last day itself
  return { original: null, title: fields.title || '', allDay, start: val(fields.start), end, location: fields.location || '', notes: fields.notes || '',
    calendar: fields.calendar || '', calendarId: fields.calendarId || (fields.calendar ? '' : defaultCalendarId || ''),
    alert: fields.alertMinutes == null ? 'none' : String(fields.alertMinutes), recurrence: '',
    scope: 'occurrence', timeZone: allDay ? localZone() : zone, zoneChanged: !allDay && !!fields.timeZone, url: fields.url || '' };
}

export function fieldsFromDraft(f) {
  const s = new Date(f.start), e = new Date(f.end);
  const zoned = !f.allDay && f.timeZone !== undefined && f.timeZone !== localZone();
  // In another zone (or floating) the typed clock times are sent without an offset; the Mac reads them in that zone.
  // All-day days are sent as dates alone, read as days on the Mac.
  const day = v => dateOnly(parseDay(v) || new Date(v));
  const out = { title: f.title.trim(), allDay: f.allDay,
    start: f.allDay ? day(f.start) : zoned ? `${f.start}:00` : isoLocal(s), end: f.allDay ? day(f.end) : zoned ? `${f.end}:00` : isoLocal(e),
    location: f.location, notes: f.notes };
  if (!f.allDay && (zoned || f.zoneChanged)) out.timeZone = f.timeZone || null;
  else if (!f.allDay && !f.original && f.timeZone) out.timeZone = f.timeZone;   // new events name their zone explicitly
  if (f.url) out.url = f.url;
  // The calendar goes by id; a bare name (older Mac or template) is sent only when there is no id.
  if (f.calendarId) out.calendarId = f.calendarId;
  else if (f.calendar) out.calendar = f.calendar;
  if (f.alert === 'none') out.alertMinutes = f.original ? -1 : undefined;
  else if (f.alert !== 'keep') out.alertMinutes = Number(f.alert);
  if (!f.original && f.recurrence) out.recurrence = f.recurrence;
  if (out.alertMinutes === undefined) delete out.alertMinutes;
  if (f.original) {
    // Compare the displayed values, not reserialized timestamps (seconds, offsets) or trimmed titles.
    const before = draftFor(f.original);
    for (const key of ['location', 'allDay', 'notes']) {
      if (before[key] === f[key]) delete out[key];
    }
    if (before.calendarId ? before.calendarId === f.calendarId : before.calendar === f.calendar && !f.calendarId) {
      delete out.calendarId; delete out.calendar;
    }
    if (before.title?.trim() === out.title) delete out.title;
    if (previewOnly(f.original)) delete out.notes;
    // A new zone or all-day mode reinterprets both clocks. A start without an end
    // makes the Mac move the end too, so include the intended end on start edits.
    const reinterpret = before.allDay !== f.allDay || (!f.allDay && before.timeZone !== f.timeZone);
    if (!reinterpret && before.start === f.start) {
      delete out.start;
      if (before.end === f.end) delete out.end;
    }
    if (!('start' in out || 'end' in out)) delete out.timeZone;
  }
  if (out.notes?.length > 10000) throw new Error('Notes are too long. Shorten them to 10,000 characters or fewer before saving.');
  return out;
}

// ---------- sidebar ----------
const WEEKDAY_INITIALS = ['S', 'M', 'T', 'W', 'T', 'F', 'S'];
function MiniMonth({ anchor, visible, onPick }) {
  const [month, setMonth] = React.useState(() => new Date(anchor.getFullYear(), anchor.getMonth(), 1));
  React.useEffect(() => { setMonth(new Date(anchor.getFullYear(), anchor.getMonth(), 1)); }, [anchor.getFullYear(), anchor.getMonth()]);
  const today = new Date();
  const from = visible[0], to = visible[visible.length - 1];
  return jsxs('div', { children: [
    jsxs('div', { className: 'alm-mhead', children: [
      jsx('span', { children: month.toLocaleDateString([], { month: 'long', year: 'numeric' }) }),
      jsx(Button, { size: 'xs', variant: 'ghost', 'aria-label': 'Previous month', onClick: () => setMonth(m => new Date(m.getFullYear(), m.getMonth() - 1, 1)), children: jsx(Codicon, { name: 'chevron-left' }) }),
      jsx(Button, { size: 'xs', variant: 'ghost', 'aria-label': 'Next month', onClick: () => setMonth(m => new Date(m.getFullYear(), m.getMonth() + 1, 1)), children: jsx(Codicon, { name: 'chevron-right' }) }),
    ] }),
    jsxs('div', { className: 'alm-mini', role: 'grid', 'aria-label': 'Choose a date', children: [
      ...WEEKDAY_INITIALS.map((d, i) => jsx('div', { className: 'h', children: d }, `h${i}`)),
      ...miniMonthDays(month).map(d => {
        const cls = [d.getMonth() !== month.getMonth() && 'out', from && d >= startOfDay(from) && d <= startOfDay(to) && 'vis', sameDay(d, today) && 'today'].filter(Boolean).join(' ');
        return jsx('button', { className: cls, 'aria-label': d.toLocaleDateString([], { weekday: 'long', month: 'long', day: 'numeric', year: 'numeric' }),
          onClick: () => onPick(d), children: d.getDate() }, d.toISOString());
      }),
    ] }),
  ] });
}

function CalendarList({ calendars, hidden, onToggle, onSetMany, showReminders, onShowReminders, reminderAccess }) {
  const groups = groupCalendars(calendars);
  const h = new Set(hidden);
  return jsxs('div', { children: [
    jsxs('div', { className: 'alm-acct', style: { marginTop: 0 }, children: [jsx('span', { children: 'Calendars' }),
      hidden.length > 0 && jsx('button', { onClick: () => onSetMany((calendars || []).map(c => c.id), true), children: 'Show all' })] }),
    ...groups.map(g => {
      const ids = g.calendars.map(c => c.id), allShown = ids.every(id => !h.has(id));
      return jsxs(React.Fragment, { children: [
        jsxs('div', { className: 'alm-acct', children: [jsx('span', { title: g.account, children: g.account }),
          jsx('button', { onClick: () => onSetMany(ids, !allShown), children: allShown ? 'Hide all' : 'Show all' })] }),
        ...g.calendars.map(c => jsxs('label', { className: 'alm-cal', style: { '--c': c.color || '#8E8E93' }, title: c.writable ? calendarLabel(c, calendars) : `${calendarLabel(c, calendars)} (read-only)`, children: [
          jsx('input', { type: 'checkbox', checked: !h.has(c.id), onChange: () => onToggle(c.id), 'aria-label': calendarLabel(c, calendars) }),
          jsx('span', { className: 'n', children: c.title }),
          !c.writable && jsx('span', { className: 'lock', 'aria-label': 'read-only', children: jsx(Codicon, { name: 'lock' }) }),
        ] }, c.id)),
      ] }, g.key);
    }),
    reminderAccess && jsxs(React.Fragment, { children: [
      jsx('div', { className: 'alm-acct', children: jsx('span', { children: 'Reminders' }) }),
      jsxs('label', { className: 'alm-cal', style: { '--c': '#8E8E93' }, children: [
        jsx('input', { type: 'checkbox', checked: showReminders, onChange: ev => onShowReminders(ev.target.checked), 'aria-label': 'Show reminders' }),
        jsx('span', { className: 'n', children: 'Show reminders' })] }),
    ] }),
  ] });
}

function useNarrow(ref, limit = 820) {
  const [narrow, setNarrow] = React.useState(false);
  React.useEffect(() => {
    const el = ref.current;
    if (!el || typeof ResizeObserver === 'undefined') return;
    const ro = new ResizeObserver(([e]) => setNarrow(e.contentRect.width < limit));
    ro.observe(el);
    return () => ro.disconnect();
  }, []);
  return narrow;
}

// ---------- page ----------
function CalendarPage({ ctx: rawCtx }) {
  let guard = guards.get(rawCtx);
  if (!guard) { guard = createWriteGuard(rawCtx); guards.set(rawCtx, guard); }
  const [recovery, setRecovery] = React.useState(guard.state);
  React.useEffect(() => guard.subscribe(setRecovery), [guard]);
  const ctx = React.useMemo(() => ({ ...rawCtx, rest: guard.rest }), [rawCtx, guard]);
  const client = useQueryClient();
  const stored = (k, d) => { try { const v = ctx.storage?.get?.(`almanac:${k}`); return v ?? d; } catch { return d; } };
  const [view, setViewRaw] = React.useState(() => stored('view', 'week'));
  const [count, setCountRaw] = React.useState(() => clampDays(stored('count', 3)));
  const [anchor, setAnchor] = React.useState(() => new Date());
  const [selected, setSelected] = React.useState(null);
  const [editing, setEditing] = React.useState(null);
  const [parked, setParked] = React.useState(null);
  const uncertain = !!recovery && !guard.active;
  const [pending, setPending] = React.useState(null);
  const [toastText, setToastText] = React.useState('');
  const [showReminders, setShowRemindersRaw] = React.useState(() => stored('reminders', true) !== false);
  const [sideOpen, setSideOpenRaw] = React.useState(() => stored('sidebar', true) !== false);
  const [hidden, setHiddenRaw] = React.useState(() => { const v = stored('hidden', []); return Array.isArray(v) ? v.filter(x => typeof x === 'string') : []; });
  const rootRef = React.useRef(null);
  const narrow = useNarrow(rootRef);
  const [overlayOpen, setOverlayOpen] = React.useState(false);
  const sideShown = narrow ? overlayOpen : sideOpen;
  const toggleSide = () => { if (narrow) setOverlayOpen(o => !o); else { setSideOpenRaw(!sideOpen); try { ctx.storage?.set?.('almanac:sidebar', !sideOpen); } catch {} } };
  const setHidden = list => { const u = [...new Set(list)]; setHiddenRaw(u); try { ctx.storage?.set?.('almanac:hidden', u); } catch {} };
  const toggleCal = id => setHidden(hidden.includes(id) ? hidden.filter(x => x !== id) : [...hidden, id]);
  const setMany = (ids, show) => setHidden(show ? hidden.filter(x => !ids.includes(x)) : [...hidden, ...ids]);
  const [span, setSpan] = React.useState(LIST_SPAN);
  const [searchInput, setSearchInput] = React.useState('');
  const [searchText, setSearchText] = React.useState('');
  React.useEffect(() => { const t = setTimeout(() => setSearchText(searchInput.trim()), 300); return () => clearTimeout(t); }, [searchInput]);
  const setView = v => { setViewRaw(v); try { ctx.storage?.set?.('almanac:view', v); } catch {} };
  const setCount = n => { const c = clampDays(n); setCountRaw(c); try { ctx.storage?.set?.('almanac:count', c); } catch {} };
  const setShowReminders = v => { setShowRemindersRaw(v); try { ctx.storage?.set?.('almanac:reminders', v); } catch {} };
  const toast = t => { setToastText(t); setTimeout(() => setToastText(x => (x === t ? '' : x)), 4000); };

  const days = view === 'list' ? [startOfDay(anchor)] : visibleDays(view, anchor, count);
  const rangeStart = days[0], rangeEnd = view === 'list' ? addDays(days[0], span) : addDays(days[days.length - 1], 1);
  const status = useQuery({ ...quiet, queryKey: [ID, 'status'], queryFn: () => ctx.rest('/cal/status', { timeoutMs: BRIDGE_TIMEOUT_MS }), staleTime: 60000 });
  const ready = status.data?.ok && status.data?.calendarAccess;
  const calendars = useQuery({ ...quiet, enabled: !!ready, queryKey: [ID, 'calendars'], queryFn: () => ctx.rest('/cal/calendars', { timeoutMs: BRIDGE_TIMEOUT_MS }), staleTime: 300000 });
  const events = useQuery({ ...quiet, enabled: !!ready, queryKey: [ID, 'events', isoLocal(rangeStart), isoLocal(rangeEnd)], refetchInterval: 60000,
    queryFn: () => ctx.rest(`/cal/events?${q({ start: isoLocal(rangeStart), end: isoLocal(rangeEnd) })}`, { timeoutMs: BRIDGE_TIMEOUT_MS }) });
  const reminders = useQuery({ ...quiet, enabled: !!ready && showReminders && !!status.data?.reminderAccess, queryKey: [ID, 'reminders'], refetchInterval: 120000,
    queryFn: () => ctx.rest('/cal/reminders', { timeoutMs: BRIDGE_TIMEOUT_MS }) });
  const list = visibleEvents(events.data?.events, hidden);
  const placed = showReminders && view !== 'list' ? placeReminders(reminders.data?.reminders, days) : [];
  const templates = useQuery({ ...quiet, enabled: !!ready, queryKey: [ID, 'templates'], staleTime: 300000,
    queryFn: () => ctx.rest('/cal/templates', { timeoutMs: BRIDGE_TIMEOUT_MS }) });
  async function fromTemplate(name) {
    try {
      const r = await ctx.rest('/cal/templates/apply', { method: 'POST', timeoutMs: BRIDGE_TIMEOUT_MS, body: { template: name, fields: { start: dateOnly(view === 'list' ? new Date() : (sameDay(anchor, new Date()) ? new Date() : anchor)) } } });
      setEditing(draftFromTemplate(r.fields || {}, calendars.data?.defaultId));
    } catch (e) { toast(`Couldn't use the template: ${errorText(e)}`); }
  }
  const refresh = () => client.invalidateQueries({ queryKey: [ID, 'events'] });
  async function reconcile() {
    try {
      await guard.reconcile(async previous => {
        // Await actual reads, not invalidateQueries (which may resolve without fetching).
        const affected = previous.start ? parseDay(previous.start) : null;
        const from = affected || rangeStart, to = affected ? addDays(affected, 2) : rangeEnd;
        await ctx.rest(`/cal/events?${q({ start: isoLocal(from), end: isoLocal(to) })}`);
        if (previous.path.includes('reminders')) await ctx.rest('/cal/reminders');
        if (previous.path.includes('attachments') && previous.event) {
          await ctx.rest(`/cal/attachments?${q(previous.event)}`);
        }
        // Open the affected date without changing calendar visibility preferences.
        if (affected) { setAnchor(affected); setView('day'); }
        setSearchInput(''); setSearchText('');
        refresh(); client.invalidateQueries({ queryKey: [ID, 'reminders'] });
        client.invalidateQueries({ queryKey: [ID, 'files'] });
      });
    } catch (e) { toast(errorText(e)); }
  }

  // keep the open details in sync with fresh data
  React.useEffect(() => {
    if (!selected) return;
    const fresh = list.find(e => e.id === selected.id && e.occurrence === selected.occurrence);
    if (fresh && (fresh.title !== selected.title || fresh.start !== selected.start || fresh.end !== selected.end || fresh.attachments !== selected.attachments)) {
      select(fresh);
    }
  }, [events.dataUpdatedAt]);

  const confirm = c => setPending(c);
  async function select(e) {
    // Object identity fences late replies, including closing and reopening the same event.
    const pending = { ...e, detailState: 'loading' };
    setSelected(pending);
    try {
      const { event } = await ctx.rest(`/cal/event?${q(refOf(e))}`, { timeoutMs: BRIDGE_TIMEOUT_MS });
      if (!event || event.id !== e.id || event.occurrence !== e.occurrence || !event.start || !event.end || typeof event.title !== 'string') {
        throw new Error('Missing or mismatched event details');
      }
      setSelected(current => current === pending ? event : current);
    } catch {
      setSelected(current => current === pending ? { ...e, detailState: 'failed' } : current);
    }
  }
  function describe(e, s = evStart(e), en = evEnd(e)) { return e.allDay ? allDayText(e) : `${fmtDay(s)}, ${fmtTime(s)} – ${fmtTime(en)}`; }
  function onMove(e, minutes, dayShift) {
    const { start: s, end: en } = movedTimes(e, dayShift, minutes);
    confirm({ title: `Move “${e.title}”?`, description: `${describe(e)}  →  ${describe(e, s, en)}${e.recurring ? ' (this occurrence only)' : ''}`, label: 'Move',
      run: async () => { await ctx.rest('/cal/events/update', { method: 'POST', timeoutMs: BRIDGE_TIMEOUT_MS, body: { event: refOf(e), expect: expectOf(e), fields: { start: wireTime(e, s), end: wireTime(e, en) } } }); refresh(); toast(`Moved “${e.title}”`); } });
  }
  function onResize(e, minutes) {
    const s = evStart(e), en = resizedEnd(e, minutes);
    if (+en === +evEnd(e)) return;
    confirm({ title: `Change the end of “${e.title}”?`, description: `${describe(e)}  →  ${describe(e, s, en)}${e.recurring ? ' (this occurrence only)' : ''}`, label: 'Change',
      run: async () => { await ctx.rest('/cal/events/update', { method: 'POST', timeoutMs: BRIDGE_TIMEOUT_MS, body: { event: refOf(e), expect: expectOf(e), fields: { end: wireTime(e, en) } } }); refresh(); toast(`Updated “${e.title}”`); } });
  }
  function onDelete(e) {
    confirm({ title: `Delete “${e.title}”?`, description: `${describe(e)} in ${e.calendar}${e.account ? ` (${e.account})` : ''}.${e.recurring ? ' Only this occurrence is deleted.' : ''}${e.attachments ? ' Its attached files stay on the Mac.' : ''}`, label: 'Delete', destructive: true,
      run: async () => { await ctx.rest('/cal/events/delete', { method: 'POST', timeoutMs: BRIDGE_TIMEOUT_MS, body: { event: refOf(e), expect: expectOf(e, null) } }); setSelected(null); refresh(); toast(`Deleted “${e.title}”`); } });
  }
  function onComplete(r) {
    confirm({ title: `Mark “${r.title}” as done?`, label: 'Done',
      run: async () => { await ctx.rest('/cal/reminders/complete', { method: 'POST', timeoutMs: BRIDGE_TIMEOUT_MS, body: { id: r.id, title: r.title } }); client.invalidateQueries({ queryKey: [ID, 'reminders'] }); } });
  }
  async function save(f) {
    const fields = fieldsFromDraft(f);
    if (f.original) {
      if (!Object.keys(fields).length) { setEditing(null); return; }
      const expect = expectOf(f.original, fields);
      let r;
      try { r = await ctx.rest('/cal/events/update', { method: 'POST', timeoutMs: BRIDGE_TIMEOUT_MS, body: { event: refOf(f.original), expect, fields, scope: f.scope } }); }
      catch (x) { if (errorCode(x) === 'changed') refresh(); throw x; }   // show the latest behind the kept draft
      if (r?.event) setSelected(r.event);
    } else {
      const r = await ctx.rest('/cal/events/create', { method: 'POST', timeoutMs: BRIDGE_TIMEOUT_MS, body: { fields } });
      if (r?.event) setSelected(r.event);
    }
    setEditing(null); refresh(); toast(f.original ? 'Saved' : `Added “${fields.title}”`);
  }

  const title = searchText ? 'Search' : view === 'list' ? `${fmtDay(days[0])} – ${fmtDay(addDays(days[0], span - 1))}, ${addDays(days[0], span - 1).getFullYear()}`
    : view === 'month' ? anchor.toLocaleDateString([], { month: 'long', year: 'numeric' })
    : days.length === 1 ? days[0].toLocaleDateString([], { weekday: 'long', month: 'long', day: 'numeric', year: 'numeric' })
      : `${fmtDay(days[0])} – ${fmtDay(days[days.length - 1])}, ${days[days.length - 1].getFullYear()}`;
  const openDay = d => { setSearchInput(''); setSearchText(''); setAnchor(d); setView('day'); };
  const newAt = start => setEditing(draftFor(null, start, calendars.data?.defaultId));
  const step = dir => {
    if (view === 'list') { setAnchor(addDays(startOfDay(anchor), dir * LIST_SPAN)); setSpan(LIST_SPAN); return; }
    setAnchor(stepAnchor(view, anchor, count, dir));
  };

  let body;
  if (status.isLoading) body = jsx('div', { style: { padding: 20 }, children: jsx(GlyphSpinner, { ariaLabel: 'Connecting to Almanac on the Mac' }) });
  else if (status.isError) body = jsx(ErrorState, { title: 'The calendar is unavailable', description: errorText(status.error) });
  else if (!status.data?.ok) body = jsx(EmptyState, { title: 'Almanac is not reachable on the Mac', description: status.data?.message || 'Check that Almanac is installed on the Mac.' });
  else if (!status.data.calendarAccess) body = jsx(EmptyState, { title: 'Almanac needs calendar access on the Mac',
    description: 'Open Almanac on the Mac and allow Calendar access. Check System Settings → Privacy & Security → Calendars if needed. Work (Microsoft 365) and Google calendars are added in System Settings → Internet Accounts on the Mac.' });
  else if (events.isError) body = jsx(ErrorState, { title: 'Could not load events', description: errorText(events.error) });
  else if (searchText) body = jsx(SearchResults, { ctx, text: searchText, hidden, onSelect: select, onOpenDay: openDay });
  else if (view === 'list') body = jsx(ListView, { from: days[0], span, events: list, reminders: showReminders ? reminders.data?.reminders : [], onSelect: select, onOpenDay: openDay, onComplete,
    onMore: () => setSpan(n => Math.min(LIST_MAX, n + LIST_SPAN)) });
  else if (view === 'month') body = jsx(MonthGrid, { anchor, days, events: list, reminders: placed, onSelect: select, onOpenDay: openDay, onNew: newAt, onComplete });
  else body = jsx(TimeGrid, { days, events: list, reminders: placed, selected, onSelect: select, onNew: newAt, onMove, onResize, onComplete, onOpenDay: openDay });

  const pickDay = d => { setSearchInput(''); setSearchText(''); setAnchor(d); if (narrow) setOverlayOpen(false); };
  const sidebar = sideShown && ready && jsxs('aside', { className: `alm-nav${narrow ? ' overlay' : ''}`, 'aria-label': 'Calendars', children: [
    jsx(MiniMonth, { anchor, visible: days, onPick: pickDay }),
    calendars.isError ? jsx('div', { style: { color: 'var(--ui-text-secondary)' }, children: `Couldn't load calendars: ${errorText(calendars.error)}` })
      : calendars.isLoading ? jsx(GlyphSpinner, { ariaLabel: 'Loading calendars' })
      : jsx(CalendarList, { calendars: calendars.data?.calendars, hidden, onToggle: toggleCal, onSetMany: setMany,
        showReminders, onShowReminders: setShowReminders, reminderAccess: !!status.data?.reminderAccess }),
  ] });

  return jsxs('main', { className: 'alm', ref: rootRef, style: { position: 'relative' }, children: [
    jsx('style', { children: CSS }),
    uncertain && jsxs('div', { role: 'alert', className: 'alm-err', children: [RECOVERY_MESSAGE,
      recovery.reloaded && hidden.length > 0 && ' Some calendars are hidden. Show the affected calendar before confirming.',
      jsx(Button, { onClick: reconcile, children: 'Reload to reconcile' }),
      jsx(Button, { disabled: !recovery.reloaded, onClick: () => { guard.acknowledge(); setPending(null); if (parked) { setEditing(parked); setParked(null); } }, children: "I've checked the outcome" })] }),
    jsxs('div', { className: 'alm-bar', children: [
      jsx(Button, { size: 'xs', variant: 'ghost', 'aria-label': sideShown ? 'Hide calendars' : 'Show calendars', 'aria-pressed': sideShown,
        title: sideShown ? 'Hide calendars' : 'Show calendars', onClick: toggleSide, children: jsx(Codicon, { name: 'layout-sidebar-left' }) }),
      jsx(Button, { size: 'xs', variant: 'outline', onClick: () => setAnchor(new Date()), children: 'Today' }),
      jsx(Button, { size: 'xs', variant: 'ghost', 'aria-label': 'Previous', onClick: () => step(-1), children: jsx(Codicon, { name: 'chevron-left' }) }),
      jsx(Button, { size: 'xs', variant: 'ghost', 'aria-label': 'Next', onClick: () => step(1), children: jsx(Codicon, { name: 'chevron-right' }) }),
      jsx('h1', { className: 'alm-title', children: title }),
      (events.isFetching || reminders.isFetching) && jsx(GlyphSpinner, { ariaLabel: 'Refreshing' }),
      jsx('div', { className: 'alm-spacer' }),
      jsx(Input, { className: 'alm-search', placeholder: 'Search events', 'aria-label': 'Search events', value: searchInput,
        onChange: ev => setSearchInput(ev.target.value), onKeyDown: ev => { if (ev.key === 'Escape') setSearchInput(''); } }),
      jsx(Seg, { value: view, onChange: v => { setView(v); if (v === 'list') setSpan(LIST_SPAN); }, items: [['day', 'Day'], ['week', 'Week'], ['days', 'Days'], ['month', 'Month'], ['list', 'List']] }),
      view === 'days' && jsx('select', { className: 'alm-native', 'aria-label': 'Number of days', value: count, onChange: ev => setCount(ev.target.value),
        children: Array.from({ length: 14 }, (_, i) => jsx('option', { value: i + 1, children: i ? `${i + 1} days` : '1 day' }, i)) }),
      jsx(Button, { size: 'xs', variant: 'ghost', title: 'Refresh', onClick: () => { refresh(); client.invalidateQueries({ queryKey: [ID, 'reminders'] }); }, children: jsx(Codicon, { name: 'refresh' }) }),
      jsx(Button, { size: 'xs', disabled: !ready, onClick: () => { const s = new Date(); s.setMinutes(0, 0, 0); s.setHours(s.getHours() + 1); newAt(s); }, children: 'New event' }),
      (templates.data?.templates || []).length > 0 && jsx('select', { className: 'alm-native', 'aria-label': 'New from template', value: '',
        onChange: ev => { const v = ev.target.value; ev.target.value = ''; if (v) fromTemplate(v); },
        children: [jsx('option', { value: '', children: 'From template…' }, ''), ...templates.data.templates.map(t => jsx('option', { value: t.name, children: t.name }, t.name))] }),
    ] }),
    jsxs('div', { className: 'alm-body', children: [
      sidebar,
      sideShown && narrow && ready && jsx('div', { className: 'alm-scrim', onClick: () => setOverlayOpen(false) }),
      jsx('div', { className: 'alm-main', children: body }),
      selected && jsx(Details, { ctx, event: selected, confirm, toast, onClose: () => setSelected(null),
        onEdit: () => setEditing(draftFor(selected)), onDelete: () => onDelete(selected) }),
    ] }),
    editing && !parked && jsx(Editor, { draft: editing, calendars: calendars.data?.calendars, uncertain, onCancel: f => { if (uncertain) setParked(f); setEditing(null); }, onSave: save }),
    pending && jsx(ConfirmDialog, { open: true, onClose: () => setPending(null), title: pending.title, description: pending.description,
      confirmLabel: pending.label || 'OK', destructive: !!pending.destructive, dismissOnConfirm: true,
      onConfirm: async () => { try { await pending.run(); } catch (e) { toast(errorCode(e) === 'changed' ? `Not saved: ${errorText(e)}` : errorText(e)); refresh(); throw e; } } }),
    toastText && jsx('div', { className: 'alm-toast', role: 'status', children: toastText }),
  ] });
}

export default {
  id: ID,
  name: 'Calendar',
  register(ctx) {
    ctx.register({ id: 'page', area: ROUTES_AREA, data: { path: '/calendar' }, render: () => jsx(CalendarPage, { ctx }) });
    ctx.register({ id: 'nav', area: SIDEBAR_NAV_AREA, data: { codicon: 'calendar', label: 'Calendar', path: '/calendar' } });
  },
};