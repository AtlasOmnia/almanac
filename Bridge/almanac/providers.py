"""Extension points for other Hermes plugins (DEVELOPMENT.md).

Almanac ships no providers. A plugin declares them at module level in its ``__init__.py`` — no import of Almanac,
and load order doesn't matter (Almanac looks at the Hermes plugins that are loaded, so disabled plugins are
never used)::

    ALMANAC_PROVIDERS = [{
        "name": "zoom", "label": "Zoom",
        "create_meeting_link": lambda event: {"url": make_zoom_meeting(event)["join_url"]},
    }]

Code running in the same process can also call ``register_provider(...)`` directly (used by tests).

Three kinds, any combination per provider:

* ``create_meeting_link(event: dict) -> {"url": str, "notes"?: str}`` — makes a call for an event
  (event = Almanac's event JSON: id, occurrence, title, start, end, timeZone?, location?).
* ``list_tasks(start: str, end: str) -> [{"id", "title", "due"?, "dueHasTime"?, "url"?, "done"?}]`` and optionally
  ``complete_task(task_id: str) -> None`` — tasks from another app shown alongside reminders.
* ``free_busy(emails: list[str], start: str, end: str) -> {email: [{"start", "end"}]}`` — other people's busy
  times, used by ``almanac_find_time`` when it's given ``attendees``.

Provider callables run in the Hermes agent process. Their results are validated and size-capped here; exceptions
are caught and reported per provider, never raised into the caller.
"""

from __future__ import annotations

import re
import threading
from dataclasses import dataclass, field
from typing import Callable, Optional

KINDS = ("meeting_link", "tasks", "free_busy")
_NAME = re.compile(r"^[a-z][a-z0-9_-]{0,31}$")
_MAX_TASKS = 500
_MAX_BUSY = 2000


class ProviderError(Exception):
    def __init__(self, code: str, message: str):
        super().__init__(message)
        self.code, self.message = code, message


@dataclass
class Provider:
    name: str
    label: str
    create_meeting_link: Optional[Callable] = None
    list_tasks: Optional[Callable] = None
    complete_task: Optional[Callable] = None
    free_busy: Optional[Callable] = None
    kinds: tuple = field(default=())


_lock = threading.Lock()
_providers: dict[str, Provider] = {}


def register_provider(*, name: str, label: str, create_meeting_link=None, list_tasks=None, complete_task=None,
                      free_busy=None) -> Provider:
    """Adds or replaces a provider. Returns it."""
    if not isinstance(name, str) or not _NAME.match(name):
        raise ValueError("provider name must be lowercase letters, digits, - or _ (max 32), starting with a letter")
    if not isinstance(label, str) or not label.strip() or len(label) > 60:
        raise ValueError("provider label must be 1–60 characters")
    for fn_name, fn in (("create_meeting_link", create_meeting_link), ("list_tasks", list_tasks),
                        ("complete_task", complete_task), ("free_busy", free_busy)):
        if fn is not None and not callable(fn):
            raise ValueError(f"{fn_name} must be callable")
    if complete_task is not None and list_tasks is None:
        raise ValueError("complete_task needs list_tasks")
    kinds = tuple(k for k, fn in (("meeting_link", create_meeting_link), ("tasks", list_tasks), ("free_busy", free_busy))
                  if fn is not None)
    if not kinds:
        raise ValueError("a provider needs at least one of create_meeting_link, list_tasks, free_busy")
    p = Provider(name, label.strip(), create_meeting_link, list_tasks, complete_task, free_busy, kinds)
    with _lock:
        _providers[name] = p
    return p


def unregister_provider(name: str) -> bool:
    with _lock:
        return _providers.pop(name, None) is not None


_DECLARED = "ALMANAC_PROVIDERS"
_PLUGIN_NS = "hermes_plugins."
_discovered: dict[str, int] = {}   # provider name -> id() of the declaring list, to re-register on reload


def _discover() -> None:
    """Registers providers declared by loaded Hermes plugins (``ALMANAC_PROVIDERS`` on the plugin module).
    Invalid declarations are skipped (a broken plugin can't break Almanac)."""
    import sys
    for mod_name, mod in list(sys.modules.items()):
        if not mod_name.startswith(_PLUGIN_NS) or mod_name.count(".") != 1 or mod is None:
            continue
        decl = getattr(mod, _DECLARED, None)
        if not isinstance(decl, (list, tuple)):
            continue
        for d in decl[:10]:
            if not isinstance(d, dict):
                continue
            name = d.get("name")
            if _discovered.get(name) == id(decl) and name in _providers:
                continue
            try:
                register_provider(name=name, label=d.get("label"), create_meeting_link=d.get("create_meeting_link"),
                                  list_tasks=d.get("list_tasks"), complete_task=d.get("complete_task"),
                                  free_busy=d.get("free_busy"))
                _discovered[name] = id(decl)
            except (ValueError, TypeError):
                continue


def list_providers(kind: Optional[str] = None) -> list[dict]:
    """[{name, label, kinds}] — what a UI or tool can offer."""
    _discover()
    with _lock:
        ps = list(_providers.values())
    return [{"name": p.name, "label": p.label, "kinds": list(p.kinds)} for p in sorted(ps, key=lambda p: p.name)
            if kind is None or kind in p.kinds]


def _get(name: str, kind: str) -> Provider:
    with _lock:
        known = name in _providers
    if not known:
        _discover()
    with _lock:
        p = _providers.get(name)
    if p is None or kind not in p.kinds:
        avail = ", ".join(x["name"] for x in list_providers(kind)) or "none installed"
        raise ProviderError("unknown_provider", f"No {kind.replace('_', ' ')} provider named \"{name}\" ({avail}).")
    return p


def _call(p: Provider, fn: Optional[Callable], *args):
    if fn is None:
        raise ProviderError("not_supported", f"{p.label} doesn't support that.")
    try:
        return fn(*args)
    except ProviderError:
        raise
    except Exception as e:  # provider bugs never escape as raw exceptions
        raise ProviderError("provider_failed", f"{p.label} failed: {type(e).__name__}.") from None


def _text(v, limit: int) -> Optional[str]:
    return v[:limit] if isinstance(v, str) else None


# --- meeting links ------------------------------------------------------------------------------------------------


def create_meeting_link(name: str, event: dict) -> dict:
    """Asks a provider for a call link for `event`. Returns {"url", "notes"?, "provider"}. Nothing is saved — the
    caller writes the link into the event (with the user's approval)."""
    p = _get(name, "meeting_link")
    r = _call(p, p.create_meeting_link, dict(event))
    url = _text(r.get("url") if isinstance(r, dict) else None, 2000)
    if not url or not re.match(r"^https://[^\s]+$", url):
        raise ProviderError("provider_failed", f"{p.label} didn't return an https link.")
    out = {"url": url, "provider": p.name}
    notes = _text(r.get("notes"), 2000)
    if notes:
        out["notes"] = notes
    return out


# --- tasks ----------------------------------------------------------------------------------------------------------


def list_tasks(start: str, end: str, names: Optional[list[str]] = None) -> dict:
    """Tasks from every tasks provider (or the named ones): {"tasks": [...], "errors": {provider: message}}."""
    tasks, errors = [], {}
    for info in list_providers("tasks"):
        if names is not None and info["name"] not in names:
            continue
        p = _get(info["name"], "tasks")
        try:
            raw = _call(p, p.list_tasks, start, end)
        except ProviderError as e:
            errors[p.name] = e.message
            continue
        for t in (raw if isinstance(raw, list) else [])[:_MAX_TASKS]:
            if not isinstance(t, dict) or not _text(t.get("id"), 200) or not _text(t.get("title"), 500):
                continue
            item = {"provider": p.name, "id": t["id"][:200], "title": t["title"][:500],
                    "done": bool(t.get("done", False)), "dueHasTime": bool(t.get("dueHasTime", False)),
                    "canComplete": p.complete_task is not None}
            for k, lim in (("due", 40), ("url", 2000)):
                v = _text(t.get(k), lim)
                if v:
                    item[k] = v
            tasks.append(item)
    tasks.sort(key=lambda t: (t.get("due") or "9999", t["title"]))
    return {"tasks": tasks, "errors": errors}


def complete_task(name: str, task_id: str) -> None:
    p = _get(name, "tasks")
    if p.complete_task is None:
        raise ProviderError("not_supported", f"{p.label} tasks can't be completed from Almanac.")
    if not isinstance(task_id, str) or not task_id or len(task_id) > 200:
        raise ProviderError("bad_request", "task id is required.")
    _call(p, p.complete_task, task_id)


# --- free/busy ------------------------------------------------------------------------------------------------------


def free_busy(emails: list[str], start: str, end: str) -> dict:
    """Busy times for each email from every free/busy provider:
    {"people": [{"who", "busy": [{start, end}]}], "unknown": [emails nobody answered for], "errors": {...}}."""
    emails = [e.strip().lower() for e in emails if isinstance(e, str) and "@" in e][:20]
    found: dict[str, list] = {}
    errors = {}
    for info in list_providers("free_busy"):
        p = _get(info["name"], "free_busy")
        try:
            raw = _call(p, p.free_busy, list(emails), start, end)
        except ProviderError as e:
            errors[p.name] = e.message
            continue
        for who, busy in (raw.items() if isinstance(raw, dict) else []):
            key = str(who).strip().lower()
            if key not in emails or not isinstance(busy, list):
                continue
            clean = [{"start": b["start"][:40], "end": b["end"][:40]} for b in busy[:_MAX_BUSY]
                     if isinstance(b, dict) and isinstance(b.get("start"), str) and isinstance(b.get("end"), str)]
            found.setdefault(key, []).extend(clean)
    return {"people": [{"who": e, "busy": found[e]} for e in emails if e in found],
            "unknown": [e for e in emails if e not in found], "errors": errors}
