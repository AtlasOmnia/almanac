"""Calendar panel routes (/cal/...) against a fake Almanac bridge."""

import importlib.util
import json
import sys
import types
from pathlib import Path

import pytest
from fastapi import FastAPI
from fastapi.testclient import TestClient

ROOT = Path(__file__).resolve().parents[1]


@pytest.fixture
def app(monkeypatch, tmp_path):
    spec = importlib.util.spec_from_file_location("almanac_plugin_api_under_test", ROOT / "dashboard" / "plugin_api.py")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    cal = sys.modules["almanac_calendar_panel_api"]
    bridge = cal._bridge()
    calls = []
    state = {"fail": None, "stored": tmp_path / "store" / "forms.pdf"}
    state["stored"].parent.mkdir()
    state["stored"].write_bytes(b"%PDF-1.4 test")
    state["root"] = state["stored"].parent

    def fake_run(req):
        calls.append(json.loads(json.dumps(req)))
        if state["fail"]:
            raise bridge.BridgeError(*state["fail"])
        op = req["op"]
        if op == "status":
            return {"ok": True, "calendarAccess": True, "reminderAccess": False}
        if op == "find":
            return {"ok": True, "events": [{"id": "E1"}], "truncated": False}
        if op == "search":
            return {"ok": True, "upcoming": [{"id": "E1"}], "past": [], "totalUpcoming": 1, "totalPast": 0, "start": "s", "end": "e"}
        if op == "templates":
            return {"ok": True, "templates": [{"name": "Gym"}]}
        if op == "apply_template":
            return {"ok": True, "template": "Gym", "fields": {"title": "Gym", **req["fields"]}}
        if op == "attach":
            p = Path(req["path"])
            state["uploaded"] = (p.name, p.read_bytes(), oct(p.parent.stat().st_mode & 0o777))
            return {"ok": True, "attachment": {"id": "A9", "fileName": p.name}}
        if op == "travel":
            return state["travel"]
        if op == "attachment_file":
            return {"ok": True, "path": str(state["stored"]), "root": str(state["root"]),
                    "attachment": {"fileName": "forms.pdf"}}
        return {"ok": True, "event": {"id": "E1"}, "deleted": {"id": "E1"}, "reminders": [], "attachments": [],
                "completed": {"id": "R1"}, "removed": {"id": "A1"}, "calendars": []}

    monkeypatch.setattr(bridge, "run_request", fake_run)
    monkeypatch.setattr(bridge, "bridge_dir", lambda: tmp_path)
    api = FastAPI()
    api.include_router(mod.router, prefix="/api/plugins/almanac")
    return TestClient(api), calls, state


B = "/api/plugins/almanac/cal"
REF = {"id": "E1", "occurrence": "2026-10-30T10:00:00-04:00"}


def test_no_phone_relay_routes(app):
    client, _, _ = app
    paths = {r.path for r in client.app.routes}
    assert paths.isdisjoint({"/api/plugins/almanac/health", "/api/plugins/almanac/pair", "/api/plugins/almanac/changes"})
    assert "/api/plugins/almanac/cal/status" in paths


def test_status_and_events(app):
    client, calls, _ = app
    assert client.get(f"{B}/status").json() == {"ok": True, "calendarAccess": True, "reminderAccess": False}
    r = client.get(f"{B}/events", params={"start": "2026-10-25T00:00:00-04:00", "end": "2026-11-01T00:00:00-04:00"})
    assert r.status_code == 200 and r.json()["events"] == [{"id": "E1"}]
    assert calls[-1] == {"op": "find", "start": "2026-10-25T00:00:00-04:00", "end": "2026-11-01T00:00:00-04:00", "limit": 2000}


def test_update_passes_expect_and_scope(app):
    client, calls, _ = app
    body = {"event": REF, "fields": {"start": "2026-10-30T11:00:00-04:00"}, "expect": {"title": "Dentist", "start": "a", "end": "b"}}
    assert client.post(f"{B}/events/update", json=body).status_code == 200
    assert calls[-1] == {"op": "update", "event": REF, "fields": body["fields"], "scope": "occurrence", "expect": body["expect"]}


SEEN = {"title": "Dentist", "start": "2026-10-30T10:00:00-04:00", "end": "2026-10-30T11:00:00-04:00"}
DIGEST = "0" * 64


def test_update_protects_each_overwritten_field(app):
    client, calls, _ = app
    expect = {**SEEN, "location": None, "notesDigest": DIGEST, "calendarId": "cal-1", "alertMinutes": [15]}
    body = {"event": REF, "fields": {"location": "Elm", "notes": "n", "calendar": "Work", "alertMinutes": -1}, "expect": expect}
    assert client.post(f"{B}/events/update", json=body).status_code == 200
    assert calls[-1]["expect"] == expect


@pytest.mark.parametrize("body", [
    {"event": REF, "fields": {"evil": 1}, "expect": SEEN},
    {"event": REF, "fields": {}, "scope": "everything", "expect": SEEN},
    {"event": {"id": ""}, "fields": {"title": "x"}, "expect": SEEN},
    {"event": REF, "fields": {"title": "x"}, "expect": {"other": 1}},
    {"event": REF, "fields": {"title": "x"}},                                               # no snapshot at all
    {"event": REF, "fields": {"title": "x"}, "expect": {"title": "Dentist"}},               # partial snapshot
    {"event": REF, "fields": {"title": "x"}, "expect": {**SEEN, "start": 5}},
    {"event": REF, "fields": {"notes": "x"}, "expect": SEEN},                               # notes unprotected
    {"event": REF, "fields": {"notes": "x"}, "expect": {**SEEN, "notes": "Bring forms"}},   # preview text is no proof
    {"event": REF, "fields": {"notes": "x"}, "expect": {**SEEN, "notesDigest": "abc"}},
    {"event": REF, "fields": {"location": "x"}, "expect": SEEN},
    {"event": REF, "fields": {"calendar": "Work"}, "expect": {**SEEN, "calendar": "Personal"}},  # identity is calendarId
    {"event": REF, "fields": {"alertMinutes": 5}, "expect": {**SEEN, "alertMinutes": [True]}},
    {"event": REF, "fields": {"allDay": True}, "expect": {**SEEN, "allDay": "no"}},
])
def test_bad_update_bodies_are_rejected_before_almanac(app, body):
    client, calls, _ = app
    assert client.post(f"{B}/events/update", json=body).status_code == 422
    assert calls == []


def test_delete_requires_a_snapshot(app):
    client, calls, _ = app
    assert client.post(f"{B}/events/delete", json={"event": REF}).status_code == 422
    assert client.post(f"{B}/events/delete", json={"event": REF, "expect": {"title": "x"}}).status_code == 422
    assert calls == []
    full = {**SEEN, "notesDigest": DIGEST, "calendarId": "cal-1"}
    assert client.post(f"{B}/events/delete", json={"event": REF, "expect": full, "scope": "future"}).status_code == 200
    assert calls[-1] == {"op": "delete", "event": REF, "scope": "future", "expect": full}


def test_conflicts_are_reported_once_and_never_retried(app):
    client, calls, state = app
    state["fail"] = ("changed", "This event was changed elsewhere after it was reviewed (title). Nothing was changed.")
    r = client.post(f"{B}/events/update", json={"event": REF, "fields": {"title": "Checkup"}, "expect": SEEN})
    assert r.status_code == 409 and r.json()["detail"] == {"code": "changed", "message": state["fail"][1]}
    assert len(calls) == 1
    state["fail"] = ("busy", "Another change to this calendar is still being saved.")
    r = client.post(f"{B}/events/update", json={"event": REF, "fields": {"title": "Checkup"}, "expect": SEEN})
    assert r.status_code == 503 and r.json()["detail"]["code"] == "busy" and len(calls) == 2


def test_almanac_errors_map_to_http_with_message(app):
    client, _, state = app
    state["fail"] = ("changed", "The event changed after it was reviewed.")
    r = client.post(f"{B}/events/delete", json={"event": REF, "expect": {"title": "x", "start": "a", "end": "b"}})
    assert r.status_code == 409 and r.json()["detail"]["message"].startswith("The event changed")
    state["fail"] = ("no_access", "Almanac doesn't have calendar access.")
    assert client.get(f"{B}/status").json() == {"ok": False, "code": "no_access", "message": "Almanac doesn't have calendar access."}


def test_calendar_id_reaches_almanac_for_create_and_move(app):
    client, calls, _ = app
    assert client.post(f"{B}/events/create", json={"fields": {"title": "x", "start": "2026-10-30T10:00:00-04:00",
                                                              "calendarId": "ex-work"}}).status_code == 200
    assert calls[-1] == {"op": "create", "fields": {"title": "x", "start": "2026-10-30T10:00:00-04:00", "calendarId": "ex-work"}}
    move = {"event": REF, "fields": {"calendarId": "ex-work"}, "expect": SEEN}
    assert client.post(f"{B}/events/update", json=move).status_code == 422
    move["expect"] = {**SEEN, "calendarId": "ic-work"}
    assert client.post(f"{B}/events/update", json=move).status_code == 200
    assert calls[-1]["expect"]["calendarId"] == "ic-work"
    assert calls[-1]["fields"] == {"calendarId": "ex-work"}


def test_calendars_include_default_id(app, monkeypatch):
    client, _, _ = app
    bridge = sys.modules["almanac_calendar_panel_api"]._bridge()
    monkeypatch.setattr(bridge, "run_request", lambda req: {"ok": True, "default": "Work", "defaultId": "ex-work",
                                                            "calendars": [{"id": "ic-work", "title": "Work"}, {"id": "ex-work", "title": "Work"}]})
    assert client.get(f"{B}/calendars").json()["defaultId"] == "ex-work"


@pytest.mark.parametrize("code,status", [("ambiguous_calendar", 422), ("calendar_mismatch", 409), ("unknown_calendar", 422),
                                         ("read_only", 403)])
def test_calendar_refusals_map_to_http(app, code, status):
    client, calls, state = app
    state["fail"] = (code, f"{code} message")
    r = client.post(f"{B}/events/create", json={"fields": {"title": "x", "start": "2026-10-30", "calendar": "Work"}})
    assert r.status_code == status and r.json()["detail"] == {"code": code, "message": f"{code} message"}
    assert [c["op"] for c in calls] == ["create"]  # no retry, no other calendar tried


def test_upload_stages_privately_keeps_name_and_cleans_up(app, tmp_path):
    client, calls, state = app
    r = client.post(f"{B}/attachments/upload", params=REF, files={"file": ("..\\..\\.agenda.pdf", b"hello", "application/pdf")})
    assert r.status_code == 200, r.text
    name, data, mode = state["uploaded"]
    assert name == "agenda.pdf" and data == b"hello" and mode == "0o700"
    assert calls[-1]["op"] == "attach" and calls[-1]["event"] == REF
    assert not list(tmp_path.glob("upload-*"))  # staging removed


def test_upload_over_25_mb_is_refused(app, monkeypatch, tmp_path):
    client, calls, _ = app
    cal = sys.modules["almanac_calendar_panel_api"]
    monkeypatch.setattr(cal, "MAX_FILE_BYTES", 10)
    r = client.post(f"{B}/attachments/upload", params=REF, files={"file": ("big.bin", b"x" * 11)})
    assert r.status_code == 413 and not any(c["op"] == "attach" for c in calls)
    assert not list(tmp_path.glob("upload-*"))


def test_download_returns_base64_and_refuses_outside_root(app):
    client, _, state = app
    r = client.get(f"{B}/attachments/download", params={**REF, "attachment": "A1"})
    import base64
    assert r.status_code == 200 and base64.b64decode(r.json()["base64"]) == b"%PDF-1.4 test"
    assert r.json()["contentType"] == "application/pdf"
    outside = state["stored"].parent.parent / "secret.txt"
    outside.write_text("no")
    state["stored"] = outside  # app reports a path outside its attachments root
    r2 = client.get(f"{B}/attachments/download", params={**REF, "attachment": "A1"})
    assert r2.status_code == 404


def test_download_refuses_symlink(app, tmp_path):
    client, _, state = app
    link = state["stored"].parent / "link.pdf"
    target = tmp_path / "elsewhere.txt"
    target.write_text("x")
    link.symlink_to(target)
    state["stored"] = link
    assert client.get(f"{B}/attachments/download", params={**REF, "attachment": "A1"}).status_code == 404


def test_reminder_complete_requires_title(app):
    client, calls, _ = app
    assert client.post(f"{B}/reminders/complete", json={"id": "R1"}).status_code == 422
    assert client.post(f"{B}/reminders/complete", json={"id": "R1", "title": "Pay rent"}).status_code == 200
    assert calls[-1] == {"op": "complete_reminder", "id": "R1", "expectTitle": "Pay rent"}


def test_search_templates_and_apply(app):
    client, calls, _ = app
    r = client.get(f"{B}/search", params={"query": "dentist main"})
    assert r.status_code == 200 and r.json()["upcoming"] == [{"id": "E1"}] and calls[-1] == {"op": "search", "query": "dentist main"}
    assert client.get(f"{B}/search", params={"query": ""}).status_code == 422
    assert client.get(f"{B}/templates").json() == {"templates": [{"name": "Gym"}]}
    r = client.post(f"{B}/templates/apply", json={"template": "Gym", "fields": {"start": "2026-11-03"}})
    assert r.json() == {"template": "Gym", "fields": {"title": "Gym", "start": "2026-11-03"}}
    assert calls[-1] == {"op": "apply_template", "template": "Gym", "fields": {"start": "2026-11-03"}}
    n = len(calls)
    for bad in ({"template": ""}, {"template": "Gym", "fields": {"title": "x"}}, {"template": "x" * 81}, {"template": "Gym", "fields": {"start": 5}}):
        assert client.post(f"{B}/templates/apply", json=bad).status_code == 422, bad
    assert len(calls) == n


def _fresh_calendar_api():
    spec = importlib.util.spec_from_file_location("almanac_plugin_api_race", ROOT / "dashboard" / "plugin_api.py")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return sys.modules["almanac_calendar_panel_api"]


def test_bridge_replaces_a_half_loaded_module():
    """A module left half-loaded (no run_request) by an earlier failure must not keep every request failing."""
    cal = _fresh_calendar_api()
    broken = types.ModuleType("almanac_panel_bridge")
    broken.__file__ = str(ROOT / "bridge.py")
    sys.modules["almanac_panel_bridge"] = broken
    b = cal._bridge()
    assert b is not broken and hasattr(b, "run_request") and hasattr(b, "BridgeError")
    assert sys.modules["almanac_panel_bridge"] is b


def test_bridge_concurrent_first_load_is_never_half_loaded(monkeypatch):
    """Many requests arriving together while bridge.py loads slowly all get the complete module."""
    import threading
    import time
    cal = _fresh_calendar_api()
    sys.modules.pop("almanac_panel_bridge", None)
    real = importlib.util.spec_from_file_location

    def slow_spec(name, location, *a, **k):
        spec = real(name, location, *a, **k)
        if name == "almanac_panel_bridge":
            orig = spec.loader.exec_module

            def slow_exec(module):
                time.sleep(0.05)   # widen the window where a half-loaded module could be seen
                orig(module)
            spec.loader.exec_module = slow_exec
        return spec

    monkeypatch.setattr(importlib.util, "spec_from_file_location", slow_spec)
    seen, errors = [], []

    def worker():
        try:
            m = cal._bridge()
            seen.append((id(m), hasattr(m, "run_request"), hasattr(m, "BridgeError")))
        except Exception as e:  # recorded, asserted below
            errors.append(repr(e))

    threads = [threading.Thread(target=worker) for _ in range(16)]
    for t in threads:
        t.start()
    for t in threads:
        t.join()
    assert not errors
    assert len(seen) == 16 and all(r and e for _, r, e in seen)
    assert len({i for i, _, _ in seen}) == 1   # loaded exactly once


# ---- travel (on-demand ETA in event details)
HOME = "123 Private Street, Example City"
TEV = {"id": "E1", "occurrence": REF["occurrence"], "title": "Site visit", "start": REF["occurrence"],
       "end": "2026-10-30T11:00:00-04:00", "location": "Exampleton General Hospital"}


def _estimate(**kw):
    t = {"minutes": 27, "transport": "driving", "origin_kind": "home", "origin_label": "home",
         "depart_by": "2026-10-30T09:33:00-04:00", "source": "apple_maps", "cached": False}
    t.update(kw)
    return {"ok": True, "event": TEV, "travel": t}


def test_travel_asks_the_bridge_once_and_returns_only_whitelisted_fields(app):
    client, calls, state = app
    state["travel"] = _estimate()
    r = client.get(f"{B}/travel", params=REF)
    assert r.status_code == 200, r.text
    assert calls == [{"op": "travel", "event": REF, "timeoutSeconds": 15}]
    assert r.json() == {"event": {"id": "E1", "occurrence": REF["occurrence"], "start": REF["occurrence"]},
                        "travel": {"minutes": 27, "transport": "driving", "origin": "home", "originLabel": "home",
                                   "departBy": "2026-10-30T09:33:00-04:00", "source": "apple_maps"}}
    assert "Exampleton" not in r.text and "location" not in r.text


def test_travel_previous_event_and_fixed_labels(app):
    client, _, state = app
    state["travel"] = _estimate(origin_kind="previous_event", origin_label="Lunch with Sam", minutes=12)
    t = client.get(f"{B}/travel", params=REF).json()["travel"]
    assert t["origin"] == "previous_event" and t["originLabel"] == "Lunch with Sam" and t["minutes"] == 12
    state["travel"] = _estimate(origin_kind="fixed", origin_label=None, source="fixed", minutes=30)
    t = client.get(f"{B}/travel", params=REF).json()["travel"]
    assert t["origin"] == "fixed" and t["originLabel"] is None and t["source"] == "fixed"


def test_travel_home_label_never_carries_an_address(app):
    """Even if a bridge build put the home address in origin_label, the route only ever says "home"."""
    client, _, state = app
    state["travel"] = _estimate(origin_label=HOME)
    r = client.get(f"{B}/travel", params=REF)
    assert r.json()["travel"]["originLabel"] == "home" and "Private Street" not in r.text


@pytest.mark.parametrize("reason,message", [
    ("no_location", "Add a location"), ("virtual_location", "online"), ("all_day", "All-day"),
    ("travel_mode_none", "Travel time is off"), ("no_origin", "home address"), ("already_there", "already there"),
    ("something_new", "isn't available"),
])
def test_travel_unavailable_reasons_have_messages(app, reason, message):
    client, _, state = app
    state["travel"] = {"ok": True, "event": TEV, "travel": None, "reason": reason}
    r = client.get(f"{B}/travel", params=REF)
    body = r.json()
    assert r.status_code == 200 and body["travel"] is None and message in body["message"]
    assert body["reason"] == (reason if reason != "something_new" else "unavailable")


def test_travel_map_errors_never_forward_the_bridge_detail(app):
    """The bridge's detail can quote the home address ("No map result for ..."); the panel gets a fixed message."""
    client, _, state = app
    state["travel"] = {"ok": True, "event": TEV, "travel": None, "reason": "eta_error",
                       "detail": f"No map result for \u201c{HOME}\u201d"}
    r = client.get(f"{B}/travel", params=REF)
    assert r.json()["reason"] == "eta_error" and "Private Street" not in r.text and "detail" not in r.json()


@pytest.mark.parametrize("detail", ["Apple Maps didn't answer within 15 s.", "Skipped: the request's 20 s time budget ran out."])
def test_travel_maps_timeout_is_reported_as_timeout(app, detail):
    client, _, state = app
    state["travel"] = {"ok": True, "event": TEV, "travel": None, "reason": "eta_error", "detail": detail}
    body = client.get(f"{B}/travel", params=REF).json()
    assert body["reason"] == "timeout" and "Try again" in body["message"]


@pytest.mark.parametrize("fail,status,code", [
    (("timeout", "Almanac didn't answer within 30 seconds. The change may or may not have been made"), 504, "timeout"),
    (("bad_request", 'Unknown op "travel".'), 501, "unsupported"),
    (("not_installed", "Almanac isn't installed."), 503, "not_installed"),
    (("not_found", "That event wasn't found."), 404, "not_found"),
    (("error", f"No map result for {HOME}"), 502, "travel_failed"),
])
def test_travel_bridge_failures(app, fail, status, code):
    client, _, state = app
    state["fail"] = fail
    r = client.get(f"{B}/travel", params=REF)
    assert r.status_code == status and r.json()["detail"]["code"] == code
    assert "change may or may not" not in r.text and "Private Street" not in r.text


@pytest.mark.parametrize("result", [
    {"ok": True, "event": {**TEV, "id": "OTHER"}, "travel": None, "reason": "no_location"},
    {"ok": True, "travel": None, "reason": "no_location"},
    _estimate(minutes="27"), _estimate(minutes=-1), _estimate(transport="teleport"),
    _estimate(origin_kind="home", source="fixed"), _estimate(depart_by=None), {"ok": True, "event": TEV, "travel": "soon"},
])
def test_travel_rejects_mismatched_or_malformed_results(app, result):
    client, _, state = app
    state["travel"] = result
    r = client.get(f"{B}/travel", params=REF)
    assert r.status_code == 502 and r.json()["detail"]["code"] == "bad_result"


def test_travel_requires_a_reference(app):
    client, calls, _ = app
    assert client.get(f"{B}/travel", params={"id": "E1"}).status_code == 422
    assert client.get(f"{B}/travel", params={"id": "E1", "occurrence": "x" * 65}).status_code == 422
    assert calls == []
