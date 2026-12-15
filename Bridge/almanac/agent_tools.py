"""Almanac agent tools: read freely; every change is approved by the user through Hermes core first.

Writes follow one pattern: validate → resolve the exact current item through Almanac → describe it in a
core approval request (``tools.approval.request_tool_approval``, rule ``almanac:v1:<action>``) → apply
with an ``expect`` snapshot so Almanac refuses if the item changed while the user was deciding.
"""

from __future__ import annotations

import json
import re
import os
from datetime import datetime
from pathlib import Path

from . import bridge, providers

MAX_ATTACH_BYTES = 25 * 1024 * 1024
_FIELD_KEYS = {"title", "start", "end", "durationMinutes", "allDay", "location", "notes", "url", "calendar", "calendarId",
               "alertMinutes", "recurrence", "timeZone"}
# The forms Almanac reads (HermesCommand/BridgeDates.parse): a date alone, a wall-clock time, or a time with an offset.
_DAY_RE = re.compile(r"\d{4}-\d{2}-\d{2}")
_WALL_RE = re.compile(r"\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(:\d{2})?")
_EXACT_RE = re.compile(r"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,9})?(Z|[+-]\d{2}:\d{2})")


class _UserError(Exception):
    pass


class _Refused(Exception):
    """A request that can't be done as asked (e.g. a calendar name shared by two accounts), with its code."""

    def __init__(self, code: str, message: str):
        super().__init__(message)
        self.code, self.message = code, message


def _json(payload: dict) -> str:
    return json.dumps(payload, ensure_ascii=False)


def _error(summary: str, code: str = "error") -> str:
    return _json({"status": "error", "code": code, "summary": summary})


def _check_args(args: dict, allowed: set):
    if not isinstance(args, dict):
        raise _UserError("Arguments must be an object.")
    unknown = set(args) - set(allowed)
    if unknown:
        raise _UserError(f"Unsupported arguments: {', '.join(sorted(unknown))}. Use the current tool schema.")


def _event_ref(args: dict) -> dict:
    ref = args.get("event")
    if not isinstance(ref, dict) or not isinstance(ref.get("id"), str) or not ref["id"].strip():
        raise _UserError("event.id is required; find the event with almanac_lookup first.")
    if not isinstance(ref.get("occurrence"), str) or not ref["occurrence"].strip():
        raise _UserError("event.occurrence is required (copy it from almanac_lookup).")
    if set(ref) - {"id", "occurrence"}:
        raise _UserError("event takes only id and occurrence.")
    return {"id": ref["id"][:500], "occurrence": ref["occurrence"][:64]}


def _date_kind(v: str) -> str | None:
    """'day', 'wall' (no offset) or 'exact'; None when Almanac wouldn't read it (also catches Feb 30)."""
    s = v.strip()
    kind = "day" if _DAY_RE.fullmatch(s) else "wall" if _WALL_RE.fullmatch(s) else "exact" if _EXACT_RE.fullmatch(s) else None
    if kind is None:
        return None
    try:
        datetime.fromisoformat(s.replace("Z", "+00:00").replace(" ", "T"))
    except ValueError:
        return None
    return kind


def _check_dates(f: dict, all_day_now: bool | None) -> None:
    """Refuse before approval what Almanac would refuse after it. `all_day_now`: the event's current all-day (None = new)."""
    kinds = {}
    for k in ("start", "end"):
        if k in f:
            kinds[k] = _date_kind(f[k])
            if kinds[k] is None:
                raise _UserError(f"fields.{k} must be a date (2026-10-30) or an ISO 8601 date-time (2026-10-30T15:00:00-04:00).")
    all_day = f.get("allDay", all_day_now if all_day_now is not None else kinds.get("start") == "day")
    if not all_day and "day" in kinds.values():
        raise _UserError("A date alone means all day. Give a time (2026-10-30T15:00) or set allDay to true.")


def _fields(args: dict, *, required: tuple = ()) -> dict:
    f = args.get("fields")
    if not isinstance(f, dict):
        raise _UserError("fields must be an object.")
    unknown = set(f) - _FIELD_KEYS
    if unknown:
        raise _UserError(f"Unsupported fields: {', '.join(sorted(unknown))}.")
    for k in required:
        if not f.get(k):
            raise _UserError(f"fields.{k} is required.")
    out = {}
    for k, v in f.items():
        if k in ("durationMinutes",) and not (isinstance(v, int) and not isinstance(v, bool) and 0 < v <= 20160):
            raise _UserError("durationMinutes must be 1–20160.")
        if k == "alertMinutes" and v is not None and not (isinstance(v, int) and not isinstance(v, bool) and 0 <= v <= 40320):
            raise _UserError("alertMinutes must be 0–40320 or null.")
        if k == "timeZone" and v is not None and not (isinstance(v, str) and len(v) <= 64
                                                      and re.fullmatch(r"(|UTC|[A-Za-z]+(/[A-Za-z0-9_+\-]+){1,2})", v)):
            raise _UserError("timeZone must be an IANA name like America/Los_Angeles, or null for floating.")
        if k == "allDay" and not isinstance(v, bool):
            raise _UserError("allDay must be true or false.")
        if k in ("title", "start", "end", "location", "notes", "url", "calendar", "recurrence") and not isinstance(v, str):
            raise _UserError(f"fields.{k} must be text.")
        if k == "calendarId" and not (isinstance(v, str) and len(v) <= 200):
            raise _UserError("fields.calendarId must be a calendar id from almanac_lookup what=calendars.")
        out[k] = v
    if "alertMinutes" in out and out["alertMinutes"] is None:
        out["alertMinutes"] = -1  # app: remove relative alerts
    return out


def _scope(args: dict) -> str:
    s = args.get("scope", "occurrence")
    if s not in ("occurrence", "future"):
        raise _UserError("scope must be occurrence or future.")
    return s


def _when(e: dict) -> str:
    def fmt(s, with_date=True):
        try:
            d = datetime.fromisoformat(s)
        except (TypeError, ValueError):
            return str(s)
        return d.strftime("%a %b %-d, %-I:%M %p") if with_date else d.strftime("%-I:%M %p")
    if e.get("allDay"):
        first = str(e.get("startDate") or e.get("start", ""))[:10]
        last = str(e.get("endDate") or e.get("end", ""))[:10] or first
        return f"{first} (all day)" if last <= first else f"{first} – {last} (all day)"
    same_day = str(e.get("start", ""))[:10] == str(e.get("end", ""))[:10]
    return f"{fmt(e.get('start'))} – {fmt(e.get('end'), with_date=not same_day)}"


def _describe(e: dict) -> str:
    cal = e.get("calendar") or "?"
    acct = f" ({e['account']})" if e.get("account") else ""
    rep = ", repeats" if e.get("recurring") else ""
    return f"“{e.get('title') or 'Untitled'}” {_when(e)} in {cal}{acct}{rep}"


def _cal_label(c: dict) -> str:
    return f"{c.get('title') or '?'} ({c['account']})" if c.get("account") else str(c.get("title") or "?")


def _match_calendar(calendars: list, cal_id, name) -> dict | None:
    """Same rule as the app's CalendarIdentity.resolve: an id is matched exactly (a name given with it must be
    that calendar's); a name alone must match exactly one calendar — whole name, else start, else anywhere in a
    name. Several accounts can each have a calendar with the same name, so a shared name is refused, never
    guessed. None when neither is given."""
    cal_id = (cal_id or "").strip() if isinstance(cal_id, str) else ""
    name = (name or "").strip() if isinstance(name, str) else ""
    low = name.lower()
    if cal_id:
        c = next((c for c in calendars if c.get("id") == cal_id), None)
        if c is None:
            raise _Refused("unknown_calendar", f"No calendar on this Mac has calendarId \"{cal_id}\". "
                                               "Look the calendars up again (almanac_lookup what=calendars).")
        if name and str(c.get("title", "")).lower() != low:
            raise _Refused("calendar_mismatch", f"calendarId {cal_id} is {_cal_label(c)}, not \"{name}\". "
                                                "Look the calendars up again.")
        return c
    if not name:
        return None
    for test in (lambda t: t == low, lambda t: t.startswith(low), lambda t: low in t):
        hits = [c for c in calendars if test(str(c.get("title", "")).lower())]
        if len(hits) == 1:
            return hits[0]
        if hits:
            listed = "; ".join(f"{_cal_label(c)} calendarId {c.get('id')}" + ("" if c.get("writable") else ", read-only")
                               for c in hits)
            raise _Refused("ambiguous_calendar", f"\"{name}\" matches {len(hits)} calendars: {listed}. "
                                                 "Pass calendarId to choose one. Nothing was changed.")
    raise _Refused("unknown_calendar", f"No calendar matches \"{name}\". Use almanac_lookup what=calendars.")


def _pin_calendar(f: dict, *, creating=False) -> dict | None:
    """Resolves fields.calendar / fields.calendarId to exactly one writable calendar before the user is asked, and
    pins it by id (with its name, so the app refuses if it was renamed meanwhile): the event goes to the calendar
    the user approved. Returns that calendar, or None when the fields don't name one."""
    named = any((f.get(k) or "").strip() for k in ("calendarId", "calendar"))
    if not named and not creating:
        return None
    response = _call({"op": "calendars"})
    cid = f.get("calendarId") if named else response.get("defaultId")
    c = _match_calendar(response.get("calendars") or [], cid, f.get("calendar"))
    if creating and not (c and c.get("id") and c.get("title") and c.get("account")):
        raise _Refused("unknown_calendar", "Cannot verify the destination calendar. Choose one explicitly.")
    if c is None:  # only blanks given
        return None
    if not c.get("writable"):
        raise _Refused("read_only", f"{_cal_label(c)} is read-only; choose a calendar you can change. Nothing was changed.")
    f["calendarId"], f["calendar"] = c["id"], c.get("title", "")
    return c


def _describe_fields(f: dict, cal: dict | None = None, event_zone: str | None = None) -> str:
    """Approval text. Clock times without an offset say which zone they're read in (Almanac reads them there).
    `event_zone`: the zone of the event being changed (None = a new event, "" = floating)."""
    if "timeZone" in f:
        wall_zone = f["timeZone"] or "floating, the Mac's clock"
    elif event_zone is None or event_zone == "":
        wall_zone = "the Mac's time zone"
    else:
        wall_zone = event_zone
    parts = []
    labels = {"title": "title", "start": "start", "end": "end", "durationMinutes": "length (min)", "allDay": "all-day",
              "location": "location", "notes": "notes", "url": "link", "calendar": "calendar",
              "alertMinutes": "alert (min before)", "recurrence": "repeats", "timeZone": "time zone"}
    for k, v in f.items():
        if k == "alertMinutes" and v == -1:
            parts.append("remove alerts")
        elif k == "calendar" and cal is not None:
            parts.append(f"calendar: {_cal_label(cal)}")
        elif k == "calendarId" and cal is not None:
            continue
        elif k == "notes":
            parts.append("notes: " + repr(v))
        elif k in ("start", "end") and isinstance(v, str) and _date_kind(v) == "day":
            parts.append(f"{labels[k]}: {v} (all day{', last day' if k == 'end' else ''})")
        elif k in ("start", "end") and isinstance(v, str) and _date_kind(v) == "wall":
            parts.append(f"{labels[k]}: {v} ({wall_zone})")
        elif k == "timeZone" and not v:
            parts.append("time zone: floating (same clock time everywhere)")
        else:
            parts.append(f"{labels.get(k, k)}: {v if v != '' else '(clear)'}")
    return "; ".join(parts)


_NO_ASK_SUMMARY = ("Calendar changes always need the user's own approval, but {why}, so Hermes can't ask. "
                   "Nothing was changed. The user can make this change in the Almanac panel, or turn "
                   "approvals on for this profile.")


def _why_core_cannot_ask() -> str | None:
    """Return why no person can be asked right now, or None when core will really ask (or reuse the user's own
    earlier session/always answer). Core's gate auto-approves under --yolo, /yolo, ``approvals.mode: off`` and
    cron/-q/unattended contexts set to approve; Almanac refuses all of those (decision 2026-11-26: writes always
    ask, even when approvals are off). If core no longer exposes these checks, refuse rather than guess."""
    try:
        from tools import approval, approval_context

        bypass = approval.is_approval_bypass_active
        no_user = approval_context._no_user_can_answer
    except Exception:
        return "this Hermes version can't confirm that a person will be asked"
    try:
        if bypass():
            return "approvals are off (approvals.mode: off or /yolo) in this profile"
        if no_user():
            return "no person is present to answer in this run (scheduled job, one-shot query or webhook)"
    except Exception:
        return "Hermes couldn't confirm that a person will be asked"
    return None


def _approve(tool: str, action: str, reason: str):
    """Core human gate (same as gapi-calendar). Returns None when approved, else a JSON denial.
    Fails closed whenever core would approve without asking a person (see ``_why_core_cannot_ask``)."""
    if len(reason) > 1200:
        raise _UserError("This change is too long to review safely. Shorten the text or use the Mac app.")
    why = _why_core_cannot_ask()
    if why is not None:
        return _json({"status": "denied", "code": "approval_unavailable",
                      "summary": _NO_ASK_SUMMARY.format(why=why)})
    try:
        from tools.approval import request_tool_approval

        decision = request_tool_approval(tool, reason, rule_key=f"almanac:v1:{action}")
    except Exception:
        return _json({"status": "denied", "code": "approval_error",
                      "summary": "Approval was unavailable, so nothing was changed."})
    if not isinstance(decision, dict) or decision.get("approved") is not True:
        return _json({"status": "denied", "code": "approval_denied",
                      "summary": "The user didn't approve this, so nothing was changed."})
    return None


def _call(request: dict) -> dict:
    return bridge.run_request(request)


def _guarded(fn):
    def wrapper(args: dict, **kwargs) -> str:
        try:
            return fn(dict(args or {}))
        except _UserError as e:
            return _error(str(e), "bad_request")
        except _Refused as e:
            return _error(e.message, e.code)
        except bridge.BridgeError as e:
            return _error(e.message, e.code)
        except Exception:  # never leak internals into the model context
            return _error("Almanac request failed unexpectedly. Nothing further was attempted.")
    wrapper.__name__ = fn.__name__
    return wrapper


# Snapshot key that protects each overwritable field (EditGuard in Sync/Sources/AlmanacSyncKit/EditGuard.swift).
_PROTECTING_KEY = {"allDay": "allDay", "timeZone": "timeZone", "location": "location", "notes": "notesDigest",
                   "url": "url", "calendar": "calendarId", "calendarId": "calendarId", "alertMinutes": "alertMinutes"}


def _expect(e: dict, fields: dict | None = None) -> dict:
    """The event as the user reviewed it: title/start/end plus the last-seen value of every field this change
    overwrites (for a delete, of every field known). Almanac refuses with ``changed`` if any of them differs now.
    A changed field that can't be protected is refused rather than sent unprotected."""
    out = {"title": e.get("title", ""), "start": e.get("start", ""), "end": e.get("end", "")}
    keys = set(_PROTECTING_KEY.values()) if fields is None else {_PROTECTING_KEY[k] for k in fields if k in _PROTECTING_KEY}
    for key in sorted(keys):
        if key in ("notesDigest", "calendarId") and not e.get(key):
            if fields is None:
                continue
            raise _UserError(f"Almanac didn't report the event's {'notes' if key == 'notesDigest' else 'calendar'} "
                             "fingerprint, so this change can't be protected from overwriting newer edits. Nothing was changed.")
        if key == "allDay":
            out[key] = bool(e.get("allDay", False))
        elif key == "alertMinutes":
            out[key] = list(e.get("alertMinutes") or [])
        else:
            out[key] = e.get(key) or None
    return out


# --- read -------------------------------------------------------------------------------------------------


@_guarded
def almanac_lookup(args: dict) -> str:
    _check_args(args, {"what", "query", "start", "end", "calendar", "calendarId", "limit", "event"})
    what = args.get("what")
    if what == "calendars":
        r = _call({"op": "calendars"})
        return _json({"status": "ok", "calendars": r.get("calendars", []), "default": r.get("default", ""),
                      "defaultId": r.get("defaultId", "")})
    if what == "events":
        req = {"op": "find"}
        for k in ("query", "start", "end", "calendar", "calendarId"):
            if isinstance(args.get(k), str) and args[k].strip():
                req[k] = args[k][:200]
        if isinstance(args.get("limit"), int):
            req["limit"] = args["limit"]
        r = _call(req)
        return _json({"status": "ok", "window": {"start": r.get("start"), "end": r.get("end")},
                      "events": r.get("events", []), "total": r.get("total", 0), "truncated": r.get("truncated", False)})
    if what == "event":
        r = _call({"op": "get", "event": _event_ref(args)})
        return _json({"status": "ok", "event": r.get("event")})
    if what == "attachments":
        r = _call({"op": "attachments", "event": _event_ref(args)})
        return _json({"status": "ok", "event": r.get("event"), "attachments": r.get("attachments", []),
                      "note": "Stored on this Mac. Authenticated remote Hermes panel users can download the full file."})
    if what == "reminders":
        req = {"op": "reminders"}
        if isinstance(args.get("query"), str) and args["query"].strip():
            req["query"] = args["query"][:200]
        if isinstance(args.get("limit"), int):
            req["limit"] = args["limit"]
        r = _call(req)
        return _json({"status": "ok", "reminders": r.get("reminders", []), "total": r.get("total", 0)})
    if what == "templates":
        r = _call({"op": "templates"})
        return _json({"status": "ok", "templates": r.get("templates", [])})
    raise _UserError("what must be events, event, reminders, calendars, attachments or templates.")


@_guarded
def almanac_find_time(args: dict) -> str:
    _check_args(args, {"durationMinutes", "start", "days", "includeWeekends", "startHour", "endHour", "limit", "title", "others",
                       "attendees"})
    req = {"op": "find_time"}
    ints = {"durationMinutes": (5, 480), "days": (1, 14), "startHour": (0, 23), "endHour": (1, 24), "limit": (1, 50)}
    for k, (lo, hi) in ints.items():
        if k in args:
            v = args[k]
            if not (isinstance(v, int) and not isinstance(v, bool) and lo <= v <= hi):
                raise _UserError(f"{k} must be {lo}–{hi}.")
            req[k] = v
    if "durationMinutes" not in req:
        raise _UserError("durationMinutes is required.")
    if "includeWeekends" in args:
        if not isinstance(args["includeWeekends"], bool):
            raise _UserError("includeWeekends must be true or false.")
        req["includeWeekends"] = args["includeWeekends"]
    for k in ("start", "title"):
        if k in args:
            if not isinstance(args[k], str):
                raise _UserError(f"{k} must be text.")
            req[k] = args[k][:200]
    others = args.get("others", [])
    if not isinstance(others, list) or len(others) > 20:
        raise _UserError("others must be a list of at most 20 people.")
    clean = []
    for o in others:
        if not isinstance(o, dict) or not isinstance(o.get("who"), str) or not isinstance(o.get("busy"), list) \
                or set(o) - {"who", "busy"} or len(o["busy"]) > 2000:
            raise _UserError("each of others needs who (text) and busy (list of {start, end}).")
        busy = []
        for b in o["busy"]:
            if not isinstance(b, dict) or set(b) != {"start", "end"} or not all(isinstance(b[k], str) for k in b):
                raise _UserError("busy entries are {start, end} date-times.")
            busy.append({"start": b["start"][:40], "end": b["end"][:40]})
        clean.append({"who": o["who"][:200], "busy": busy})
    unchecked = []
    attendees = args.get("attendees", [])
    if not isinstance(attendees, list) or len(attendees) > 20 or not all(isinstance(a, str) for a in attendees):
        raise _UserError("attendees must be a list of at most 20 emails.")
    if attendees:
        from datetime import date, timedelta
        first = (args.get("start") or "")[:10] or date.today().isoformat()
        try:
            d0 = date.fromisoformat(first)
        except ValueError:
            raise _UserError("start must be a date (YYYY-MM-DD) or ISO date-time.")
        span = req.get("days", 5) * 2 + 4
        fb = providers.free_busy(attendees, d0.isoformat(), (d0 + timedelta(days=span + 1)).isoformat())
        clean += fb["people"]
        unchecked = fb["unknown"]
    if clean:
        req["others"] = clean[:20]
    r = _call(req)
    out = {"status": "ok", "times": r.get("times", []), "total": r.get("total", 0), "people": r.get("people", []),
           "workingHours": r.get("workingHours"), "text": r.get("text", "")}
    if unchecked:
        out["notChecked"] = unchecked
        out["note"] = ("No free/busy provider could check these people, so the times only account for the others."
                       if providers.list_providers("free_busy") else
                       "No free/busy provider plugin is installed, so only the user's own calendars were checked.")
    return _json(out)


# --- events -----------------------------------------------------------------------------------------------


@_guarded
def almanac_event_create(args: dict) -> str:
    _check_args(args, {"fields", "template"})
    template = args.get("template")
    if template is not None:
        if not isinstance(template, str) or not template.strip() or len(template) > 80:
            raise _UserError("template must be a template name.")
        given = args.get("fields") or {}
        _fields({"fields": given})  # validate only; null alert stays null for the app
        resolved = _call({"op": "apply_template", "template": template.strip(), "fields": given})
        f = _fields({"fields": resolved.get("fields") or {}}, required=("title", "start"))
        label = f"Add calendar event from template “{resolved.get('template', template)}” — "
    else:
        f = _fields(args, required=("title", "start"))
        label = "Add calendar event — "
    _check_dates(f, None)
    cal = _pin_calendar(f, creating=True)
    denied = _approve("almanac_event_create", "create", label + _describe_fields(f, cal))
    if denied:
        return denied
    r = _call({"op": "create", "fields": f})
    e = r.get("event") or {}
    return _json({"status": "ok", "summary": "Added " + _describe(e), "event": e,
                  "undo": {"tool": "almanac_event_delete", "event": {"id": e.get("id"), "occurrence": e.get("occurrence")}}})


@_guarded
def almanac_event_update(args: dict) -> str:
    _check_args(args, {"event", "fields", "scope"})
    ref, f, scope = _event_ref(args), _fields(args), _scope(args)
    if not f:
        raise _UserError("fields is empty; nothing to change.")
    current = _call({"op": "get", "event": ref}).get("event") or {}
    if not current.get("editable", False):
        return _error(f"{_describe(current)} is in a read-only calendar.", "read_only")
    _check_dates(f, bool(current.get("allDay")))

    cal = _pin_calendar(f)

    if "notes" in f and current.get("notesTruncated"):
        raise _UserError(f"The notes of {_describe(current)} are longer than Almanac can show, so they can only be "
                         "edited in Calendar on the Mac. Nothing was changed.")
    expect = _expect(current, f)
    which = " (this and all later occurrences)" if scope == "future" and current.get("recurring") else ""
    zone = "" if not current.get("allDay") and not current.get("timeZone") else current.get("timeZone")
    denied = _approve("almanac_event_update", "update",
                      f"Change {_describe(current)}{which} → {_describe_fields(f, cal, zone)}")
    if denied:
        return denied
    r = _call({"op": "update", "event": ref, "fields": f, "scope": scope, "expect": expect})
    before, after = r.get("before") or current, r.get("event") or {}
    undo_fields = {k: before.get(k) for k in ("title", "start", "end", "location") if k in f or k in ("start", "end")}
    if cal is not None:  # moved: undo names the original calendar by id, not by a name another account may share
        undo_fields.update(calendarId=before.get("calendarId"), calendar=before.get("calendar"))
    return _json({"status": "ok", "summary": f"Changed to {_describe(after)}", "before": before, "event": after,
                  "undo": {"tool": "almanac_event_update",
                           "event": {"id": after.get("id"), "occurrence": after.get("occurrence")},
                           "fields": {k: v for k, v in undo_fields.items() if v is not None}}})


@_guarded
def almanac_event_delete(args: dict) -> str:
    _check_args(args, {"event", "scope"})
    ref, scope = _event_ref(args), _scope(args)
    current = _call({"op": "get", "event": ref}).get("event") or {}
    if not current.get("editable", False):
        return _error(f"{_describe(current)} is in a read-only calendar.", "read_only")
    which = (" and every later occurrence" if scope == "future" else " (this occurrence only)") if current.get("recurring") else ""
    files = f" It has {current['attachments']} attached file(s); the local copies are retained." if current.get("attachments") else ""
    denied = _approve("almanac_event_delete", "delete", f"Delete {_describe(current)}{which}.{files}")
    if denied:
        return denied
    r = _call({"op": "delete", "event": ref, "scope": scope, "expect": _expect(current, None)})
    gone = r.get("deleted") or current
    return _json({"status": "ok", "summary": f"Deleted {_describe(gone)}", "deleted": gone,
                  "undo": {"tool": "almanac_event_create",
                           "note": "Recreate from the snapshot if asked; guests and repeat rules are not restored."}})


# --- reminders --------------------------------------------------------------------------------------------


@_guarded
def almanac_reminder_create(args: dict) -> str:
    _check_args(args, {"fields"})
    f = args.get("fields")
    if not isinstance(f, dict) or set(f) - {"title", "due", "list", "notes"}:
        raise _UserError("fields takes title, due, list and notes.")
    if not isinstance(f.get("title"), str) or not f["title"].strip():
        raise _UserError("fields.title is required.")
    if any(not isinstance(v, str) for v in f.values()):
        raise _UserError("Reminder fields must be text.")
    if f.get("due", "").strip() and _date_kind(f["due"]) is None:
        raise _UserError("fields.due must be a date (2026-10-30) or an ISO 8601 date-time (2026-10-30T15:00:00-04:00).")
    if len(f["title"]) > 500:
        raise _UserError("Reminder titles must be at most 500 characters.")
    fields = dict(f)
    inventory = _call({"op": "reminder_lists"})
    hint = fields.get("list", "").strip().casefold()
    lists = inventory.get("lists") or []
    if hint:
        matches = [c for c in lists if c["title"].casefold() == hint]
    else:
        matches = [c for c in lists if c["id"] == inventory.get("defaultId")]
    if len(matches) != 1:
        raise _Refused("ambiguous_list" if matches else "unknown_list",
                       "Choose an exact, unique Reminders list name. Nothing was changed.")
    target = matches[0]
    if target.get("writable") is not True or not all(target.get(k) for k in ("id", "title", "account", "accountId")):
        raise _Refused("read_only", "Cannot verify a writable list and account. Nothing was changed.")
    fields.update(list=target["title"], listId=target["id"], accountId=target["accountId"], account=target["account"])
    desc = f"{fields['title']!r}; list: {target['title']!r}; account: {target['account']!r}"
    if fields.get("due"):
        desc += f"; due: {fields['due']!r}"
    reason = desc + (f"; notes: {fields['notes']!r}" if fields.get("notes") else "")
    denied = _approve("almanac_reminder_create", "reminder_create", "Add reminder " + reason)
    if denied:
        return denied
    r = _call({"op": "create_reminder_pinned", "fields": fields})
    return _json({"status": "ok", "summary": "Added reminder " + desc, "reminder": r.get("reminder")})


@_guarded
def almanac_reminder_change(args: dict) -> str:
    _check_args(args, {"id", "action"})
    rid, action = args.get("id"), args.get("action")
    if not isinstance(rid, str) or not rid.strip():
        raise _UserError("id is required (from almanac_lookup what=reminders).")
    if action not in ("complete", "delete"):
        raise _UserError("action must be complete or delete.")
    listed = _call({"op": "reminders", "limit": 200}).get("reminders", [])
    current = next((x for x in listed if x.get("id") == rid), None)
    if current is None:
        return _error("That reminder wasn't found among open reminders.", "not_found")
    verb = "Complete" if action == "complete" else "Delete"
    denied = _approve("almanac_reminder_change", "reminder_change",
                      f"{verb} reminder “{current.get('title', '')}” in {current.get('list') or 'Reminders'}")
    if denied:
        return denied
    op = "complete_reminder" if action == "complete" else "delete_reminder"
    r = _call({"op": op, "id": rid, "expectTitle": current.get("title", "")})
    return _json({"status": "ok", "summary": f"{verb}d reminder “{current.get('title', '')}”",
                  "reminder": r.get("completed") or r.get("deleted")})


# --- attachments ------------------------------------------------------------------------------------------

_DENIED_DIRS = ("/etc", "/private/etc", "/private/var/db", "/System", "/Library/Keychains")
# Hidden folders under home that hold credentials or app state. Hermes's own cache/media folders stay allowed,
# because files the user sends to Hermes (e.g. from the phone) are stored there.
_SENSITIVE_HOME_DIRS = {".ssh", ".gnupg", ".aws", ".azure", ".kube", ".docker", ".password-store", ".config",
                        ".netrc", ".npmrc", ".pypirc", ".git-credentials", ".local", ".zsh_sessions", ".Trash"}


def _allowed_hidden(rel_parts: tuple) -> bool:
    if rel_parts and rel_parts[0] == ".hermes":
        return any(p in ("cache", "media", "attachments", "uploads", "documents") for p in rel_parts[1:-1])
    return not (rel_parts and rel_parts[0] in _SENSITIVE_HOME_DIRS)


def _checked_file(path) -> Path:
    if not isinstance(path, str) or not path.startswith("/") or "\x00" in path:
        raise _UserError("path must be an absolute file path on the Mac.")
    real = Path(os.path.realpath(path))
    if real.name.startswith(".") or real.name == ".env":
        raise _UserError("Hidden files can't be attached.")
    try:
        rel = real.relative_to(Path.home())
        if rel.parts[:2] == ("Library", "Keychains") or not _allowed_hidden(rel.parts):
            raise _UserError("Files in that folder can't be attached (it holds credentials or app data).")
    except ValueError:
        pass
    if any(str(real) == d or str(real).startswith(d + "/") for d in _DENIED_DIRS):
        raise _UserError("Files in system folders can't be attached.")
    if not real.is_file():
        raise _UserError("No file at that path.")
    size = real.stat().st_size
    if size > MAX_ATTACH_BYTES:
        raise _UserError(f"That file is {size / 1048576:.1f} MB; attachments must be 25 MB or smaller.")
    return real


@_guarded
def almanac_attachment_add(args: dict) -> str:
    _check_args(args, {"event", "path"})
    ref = _event_ref(args)
    real = _checked_file(args.get("path"))
    current = _call({"op": "get", "event": ref}).get("event") or {}
    size = real.stat().st_size
    denied = _approve("almanac_attachment_add", "attach",
                      f"Attach {real.name} ({size / 1024:.0f} KB, {real}) to {_describe(current)}. "
                      "Stored on this Mac. Authenticated remote Hermes panel users can download the full file.")
    if denied:
        return denied
    r = _call({"op": "attach", "event": ref, "path": str(real)})
    att = r.get("attachment") or {}
    return _json({"status": "ok", "summary": f"Attached {att.get('fileName', real.name)} to {_describe(current)}",
                  "attachment": att, "note": "Stored on this Mac. Authenticated remote Hermes panel users can download the full file.",
                  "undo": {"tool": "almanac_attachment_remove", "event": ref, "attachment_id": att.get("id")}})


@_guarded
def almanac_attachment_remove(args: dict) -> str:
    _check_args(args, {"event", "attachment_id"})
    ref = _event_ref(args)
    aid = args.get("attachment_id")
    if not isinstance(aid, str) or not aid.strip():
        raise _UserError("attachment_id is required (from almanac_lookup what=attachments).")
    listing = _call({"op": "attachments", "event": ref})
    current, files = listing.get("event") or {}, listing.get("attachments", [])
    att = next((a for a in files if a.get("id") == aid), None)
    if att is None:
        return _error("That attachment isn't on this event.", "not_found")
    denied = _approve("almanac_attachment_remove", "detach",
                      f"Remove {att.get('fileName')} from {_describe(current)} and delete Almanac's copy of it.")
    if denied:
        return denied
    _call({"op": "detach", "event": ref, "attachmentId": aid})
    return _json({"status": "ok", "summary": f"Removed {att.get('fileName')} from {_describe(current)}"})


HANDLERS = {
    "almanac_lookup": almanac_lookup,
    "almanac_find_time": almanac_find_time,
    "almanac_event_create": almanac_event_create,
    "almanac_event_update": almanac_event_update,
    "almanac_event_delete": almanac_event_delete,
    "almanac_reminder_create": almanac_reminder_create,
    "almanac_reminder_change": almanac_reminder_change,
    "almanac_attachment_add": almanac_attachment_add,
    "almanac_attachment_remove": almanac_attachment_remove,
}
