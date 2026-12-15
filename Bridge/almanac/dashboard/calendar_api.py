"""Calendar panel routes (/api/plugins/almanac/cal/...) for the Hermes desktop panel.

The panel runs in the Hermes window (Mac or a remote client such as the Windows PC); every request is served
here on the Mac and handed to the Almanac app's headless command mode, so the Mac's calendar accounts
(including work Exchange/Microsoft 365 and Google added in Internet Accounts) are used without signing in on
the client. Changes are confirmed by the user in the panel before they are sent, and updates/deletes carry the
reviewed title/start/end plus the last-seen value of every field they overwrite (``expect``), so Almanac refuses if
the event changed meanwhile. Almanac checks it again under its edit lock; nothing here retries.

Imported by file path (no package context); bridge.py is loaded under a private module name.
"""
from __future__ import annotations

import base64
import importlib.util
import mimetypes
import os
import shutil
import sys
import threading
import uuid
from pathlib import Path

from fastapi import APIRouter, File, HTTPException, Query, UploadFile

_ROOT = Path(__file__).resolve().parents[1]
_BRIDGE_NAME = "almanac_panel_bridge"
MAX_FILE_BYTES = 25 * 1024 * 1024
MAX_JSON_FIELDS = {"title", "start", "end", "durationMinutes", "allDay", "location", "notes", "url", "calendar", "calendarId",
                   "alertMinutes", "recurrence", "timeZone"}


_BRIDGE_LOCK = threading.Lock()


def _bridge():
    """The plugin's bridge.py, loaded once per process.

    Requests run concurrently in the server's thread pool, so the module is loaded under a lock and published in
    sys.modules only after it has fully executed; a half-loaded module would answer AttributeError (seen as a 500).
    """
    path = str(_ROOT / "bridge.py")
    mod = sys.modules.get(_BRIDGE_NAME)
    if mod is not None and getattr(mod, "__file__", None) == path and hasattr(mod, "run_request"):
        return mod
    with _BRIDGE_LOCK:
        mod = sys.modules.get(_BRIDGE_NAME)
        if mod is not None and getattr(mod, "__file__", None) == path and hasattr(mod, "run_request"):
            return mod
        spec = importlib.util.spec_from_file_location(_BRIDGE_NAME, _ROOT / "bridge.py")
        fresh = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(fresh)
        sys.modules[_BRIDGE_NAME] = fresh
        return fresh


def _run(request: dict) -> dict:
    b = _bridge()
    try:
        return b.run_request(request)
    except b.BridgeError as e:
        status = {"no_access": 403, "not_found": 404, "changed": 409, "read_only": 403, "bad_request": 422,
                  "unknown_calendar": 422, "ambiguous_calendar": 422, "calendar_mismatch": 409,
                  "timeout": 504, "not_installed": 503, "busy": 503}.get(e.code, 502)
        detail = {"code": e.code, "message": e.message}
        if e.uncertain:
            detail["uncertain"] = True
        raise HTTPException(status_code=status, detail=detail) from None


def _ref(id: str, occurrence: str) -> dict:
    if not id or len(id) > 500 or not occurrence or len(occurrence) > 64:
        raise HTTPException(status_code=422, detail={"code": "bad_request", "message": "id and occurrence are required."})
    return {"id": id, "occurrence": occurrence}


def _body_ref(body: dict) -> dict:
    ref = body.get("event")
    if not isinstance(ref, dict):
        raise HTTPException(status_code=422, detail={"code": "bad_request", "message": "event is required."})
    return _ref(str(ref.get("id") or ""), str(ref.get("occurrence") or ""))


def _fields(body: dict) -> dict:
    f = body.get("fields")
    if not isinstance(f, dict) or set(f) - MAX_JSON_FIELDS:
        raise HTTPException(status_code=422, detail={"code": "bad_request", "message": "Unsupported event fields."})
    return f


# Same rules as EditGuard (Sync/Sources/AlmanacSyncKit/EditGuard.swift), checked before Almanac is launched.
EXPECT_REQUIRED = ("title", "start", "end")
EXPECT_OPTIONAL = ("allDay", "timeZone", "location", "notesDigest", "url", "calendarId", "alertMinutes")
PROTECTING_KEY = {"title": "title", "start": "start", "end": "end", "durationMinutes": "end", "allDay": "allDay",
                  "timeZone": "timeZone", "location": "location", "notes": "notesDigest", "url": "url",
                  "calendar": "calendarId", "calendarId": "calendarId", "alertMinutes": "alertMinutes"}


def _bad(message: str):
    raise HTTPException(status_code=422, detail={"code": "bad_request", "message": message})


def _expect(body: dict, fields: dict | None) -> dict:
    """The event as last seen. Required for every update/delete, and must cover each field the update changes."""
    e = body.get("expect")
    if not isinstance(e, dict) or any(k not in e for k in EXPECT_REQUIRED):
        _bad("Edits need expect {title, start, end}: the event as it was last seen.")
    extra = set(e) - set(EXPECT_REQUIRED) - set(EXPECT_OPTIONAL)
    if extra:
        _bad(f"expect does not take {', '.join(sorted(extra))}.")
    if not isinstance(e["title"], str) or not all(isinstance(e[k], str) and 0 < len(e[k]) <= 64 for k in ("start", "end")):
        _bad("expect.title, start and end must be text.")
    for k in ("timeZone", "location", "url"):
        if k in e and e[k] is not None and not isinstance(e[k], str):
            _bad(f"expect.{k} must be text or null.")
    if "allDay" in e and not isinstance(e["allDay"], bool):
        _bad("expect.allDay must be true or false.")
    if "calendarId" in e and not (isinstance(e["calendarId"], str) and 0 < len(e["calendarId"]) <= 500):
        _bad("expect.calendarId must be a calendar id.")
    if "notesDigest" in e and not (isinstance(e["notesDigest"], str) and len(e["notesDigest"]) == 64
                                   and all(c in "0123456789abcdef" for c in e["notesDigest"])):
        _bad("expect.notesDigest must be the notesDigest from the event's details.")
    if "alertMinutes" in e and not (isinstance(e["alertMinutes"], list) and len(e["alertMinutes"]) <= 50 and all(
            isinstance(m, int) and not isinstance(m, bool) for m in e["alertMinutes"])):
        _bad("expect.alertMinutes must be a list of minutes.")
    for k in sorted(fields or {}):
        key = PROTECTING_KEY.get(k)
        if key and key not in e:
            _bad(f"Changing {k} needs expect.{key} as last seen, so a change made meanwhile isn't overwritten.")
    return e


def _scope(body: dict) -> str:
    s = body.get("scope", "occurrence")
    if s not in ("occurrence", "future"):
        raise HTTPException(status_code=422, detail={"code": "bad_request", "message": "scope must be occurrence or future."})
    return s


router = APIRouter(prefix="/cal")


@router.get("/status")
def status():
    try:
        r = _run({"op": "status"})
        return {"ok": True, "calendarAccess": r.get("calendarAccess", False), "reminderAccess": r.get("reminderAccess", False)}
    except HTTPException as e:
        if e.status_code in (502, 503, 504):
            raise
        return {"ok": False, **(e.detail if isinstance(e.detail, dict) else {})}


@router.get("/calendars")
def calendars():
    r = _run({"op": "calendars"})
    return {"calendars": r.get("calendars", []), "default": r.get("default", ""), "defaultId": r.get("defaultId", "")}


@router.get("/events")
def events(start: str = Query(..., max_length=64), end: str = Query(..., max_length=64)):
    r = _run({"op": "find", "start": start, "end": end, "limit": 2000})
    return {"events": r.get("events", []), "truncated": r.get("truncated", False)}


@router.get("/search")
def search(query: str = Query(..., min_length=1, max_length=200)):
    r = _run({"op": "search", "query": query})
    return {k: r.get(k) for k in ("upcoming", "past", "totalUpcoming", "totalPast", "start", "end")}


@router.get("/templates")
def templates():
    return {"templates": _run({"op": "templates"}).get("templates", [])}


@router.post("/templates/apply")
def apply_template(body: dict):
    """Event fields from a template (nothing is saved; the panel opens its editor with them)."""
    name = body.get("template")
    if not isinstance(name, str) or not name.strip() or len(name) > 80:
        raise HTTPException(status_code=422, detail={"code": "bad_request", "message": "template is required."})
    given = body.get("fields") or {}
    if not isinstance(given, dict) or set(given) - {"start"} or not all(isinstance(v, str) and len(v) <= 64 for v in given.values()):
        raise HTTPException(status_code=422, detail={"code": "bad_request", "message": "fields takes start only."})
    r = _run({"op": "apply_template", "template": name.strip(), "fields": given})
    return {"template": r.get("template"), "fields": r.get("fields", {})}


@router.get("/event")
def event(id: str = Query(..., max_length=500), occurrence: str = Query(..., max_length=64)):
    return {"event": _run({"op": "get", "event": _ref(id, occurrence)}).get("event")}


@router.post("/events/create")
def create(body: dict):
    return {"event": _run({"op": "create", "fields": _fields(body)}).get("event")}


@router.post("/events/update")
def update(body: dict):
    fields = _fields(body)
    req = {"op": "update", "event": _body_ref(body), "fields": fields, "scope": _scope(body), "expect": _expect(body, fields)}
    return {"event": _run(req).get("event")}


@router.post("/events/delete")
def delete(body: dict):
    req = {"op": "delete", "event": _body_ref(body), "scope": _scope(body), "expect": _expect(body, None)}
    r = _run(req)
    return {"deleted": r.get("deleted"), "attachmentsKept": r.get("attachmentsKept", 0)}


TRAVEL_REASONS = {
    "no_location": "Add a location to estimate travel time.",
    "virtual_location": "This event is online, so there's no travel time.",
    "all_day": "All-day events have no travel time.",
    "travel_mode_none": "Travel time is off for this event. Turn it on in Almanac on the Mac.",
    "no_origin": "Add a home address in Almanac's Travel settings on the Mac.",
    "already_there": "You're already there from the previous event.",
    "timeout": "Apple Maps didn't answer in time. Try again.",
    "eta_error": "Apple Maps couldn't estimate this trip.",
}
_TRAVEL_KEPT_ERRORS = {"no_access", "not_found", "not_installed"}


def _travel_error(status: int, code: str, message: str) -> HTTPException:
    return HTTPException(status_code=status, detail={"code": code, "message": message})


@router.get("/travel")
def travel(id: str = Query(..., max_length=500), occurrence: str = Query(..., max_length=64)):
    """On-demand Apple Maps ETA and leave-by time for one event, via the bridge `travel` op (read-only).

    Only whitelisted fields are returned: no event location, no origin address, and never the bridge's
    error `detail` (it can quote the place Apple Maps couldn't find, including the home address).
    """
    ref = _ref(id, occurrence)
    b = _bridge()
    try:
        r = b.run_request({"op": "travel", "event": ref, "timeoutSeconds": 15})
    except b.BridgeError as e:
        if e.code == "timeout":
            raise _travel_error(504, "timeout", "Almanac didn't answer in time. Try again.") from None
        if e.code == "bad_request" and e.message.startswith("Unknown op"):
            raise _travel_error(501, "unsupported", "Update Almanac on the Mac to check travel times.") from None
        if e.code in _TRAVEL_KEPT_ERRORS or e.code == "busy":
            raise _travel_error({"no_access": 403, "not_found": 404, "not_installed": 503, "busy": 503}[e.code], e.code, e.message) from None
        raise _travel_error(502, "travel_failed", "Couldn't check travel time.") from None
    ev = r.get("event") if isinstance(r.get("event"), dict) else {}
    if ev.get("id") != ref["id"] or not isinstance(ev.get("start"), str):
        raise _travel_error(502, "bad_result", "Almanac returned travel for a different event.")
    out = {"event": {"id": ref["id"], "occurrence": ref["occurrence"], "start": ev["start"][:64]}}
    t = r.get("travel")
    if t is None:
        reason = r.get("reason") if isinstance(r.get("reason"), str) else ""
        detail = r.get("detail") if isinstance(r.get("detail"), str) else ""
        if reason == "eta_error" and ("didn't answer within" in detail or "time budget" in detail):
            reason = "timeout"
        out.update(travel=None, reason=reason if reason in TRAVEL_REASONS else "unavailable",
                   message=TRAVEL_REASONS.get(reason, "Travel time isn't available for this event."))
        return out
    t = t if isinstance(t, dict) else {}
    kind, source, minutes, depart = t.get("origin_kind"), t.get("source"), t.get("minutes"), t.get("depart_by")
    if (type(minutes) is not int or minutes < 0 or not isinstance(depart, str) or len(depart) > 64
            or t.get("transport") not in ("driving", "transit", "walking")
            or (kind, source) not in {("home", "apple_maps"), ("previous_event", "apple_maps"), ("fixed", "fixed")}):
        raise _travel_error(502, "bad_result", "Almanac returned an unexpected travel estimate.")
    label = None
    if kind == "home":
        label = "home"
    elif kind == "previous_event":
        label = str(t.get("origin_label") or "previous event")[:200]
    out["travel"] = {"minutes": minutes, "transport": t["transport"], "origin": kind, "originLabel": label,
                     "departBy": depart, "source": source}
    return out


@router.get("/reminders")
def reminders():
    r = _run({"op": "reminders", "limit": 200})
    return {"reminders": r.get("reminders", [])}


@router.post("/reminders/complete")
def complete_reminder(body: dict):
    rid, title = body.get("id"), body.get("title")
    if not isinstance(rid, str) or not rid or not isinstance(title, str):
        raise HTTPException(status_code=422, detail={"code": "bad_request", "message": "id and title are required."})
    return {"completed": _run({"op": "complete_reminder", "id": rid, "expectTitle": title}).get("completed")}


@router.get("/attachments")
def attachments(id: str = Query(..., max_length=500), occurrence: str = Query(..., max_length=64)):
    r = _run({"op": "attachments", "event": _ref(id, occurrence)})
    return {"attachments": r.get("attachments", [])}


@router.get("/attachments/download")
def download(id: str = Query(..., max_length=500), occurrence: str = Query(..., max_length=64),
             attachment: str = Query(..., max_length=64)):
    r = _run({"op": "attachment_file", "event": _ref(id, occurrence), "attachmentId": attachment})
    path, root = Path(r.get("path", "")), Path(r.get("root", ""))
    try:
        real = Path(os.path.realpath(path))
        real.relative_to(Path(os.path.realpath(root)))
    except ValueError:
        raise HTTPException(status_code=404, detail={"code": "not_found", "message": "The stored copy is missing."}) from None
    if path.is_symlink() or not real.is_file() or real.stat().st_size > MAX_FILE_BYTES:
        raise HTTPException(status_code=404, detail={"code": "not_found", "message": "The stored copy is missing."})
    name = (r.get("attachment") or {}).get("fileName") or real.name
    return {"fileName": name, "contentType": mimetypes.guess_type(name)[0] or "application/octet-stream",
            "base64": base64.b64encode(real.read_bytes()).decode("ascii")}


@router.post("/attachments/upload")
def upload(id: str = Query(..., max_length=500), occurrence: str = Query(..., max_length=64),
           file: UploadFile = File(...)):
    ref = _ref(id, occurrence)
    name = os.path.basename((file.filename or "file").replace("\\", "/")).strip() or "file"
    while name.startswith("."):
        name = name[1:] or "file"
    staging = _bridge().bridge_dir() / f"upload-{uuid.uuid4().hex}"
    staging.mkdir(mode=0o700)
    target = staging / name[:200]
    try:
        size = 0
        with open(target, "wb") as out:
            while chunk := file.file.read(1024 * 1024):
                size += len(chunk)
                if size > MAX_FILE_BYTES:
                    raise HTTPException(status_code=413, detail={"code": "too_large",
                                                                 "message": "Files must be 25 MB or smaller."})
                out.write(chunk)
        r = _run({"op": "attach", "event": ref, "path": str(target)})
        return {"attachment": r.get("attachment")}
    finally:
        shutil.rmtree(staging, ignore_errors=True)


@router.post("/attachments/remove")
def remove_attachment(body: dict):
    aid = body.get("attachmentId")
    if not isinstance(aid, str) or not aid:
        raise HTTPException(status_code=422, detail={"code": "bad_request", "message": "attachmentId is required."})
    r = _run({"op": "detach", "event": _body_ref(body), "attachmentId": aid})
    return {"removed": r.get("removed")}
