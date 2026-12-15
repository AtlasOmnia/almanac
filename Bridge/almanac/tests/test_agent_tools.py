"""Offline tests for the Almanac agent tools: fake Almanac bridge, fake core approval."""

import json
import sys
import types
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from almanac import agent_tools, bridge, schemas  # noqa: E402

EVENT = {"id": "EV1", "occurrence": "2026-10-30T15:00:00-04:00", "title": "Dentist", "start": "2026-10-30T15:00:00-04:00",
         "end": "2026-10-30T16:00:00-04:00", "allDay": False, "calendar": "Personal", "account": "iCloud",
         "editable": True, "recurring": False, "attachments": 0}
REF = {"id": "EV1", "occurrence": "2026-10-30T15:00:00-04:00"}


class FakeAlmanac:
    def __init__(self):
        self.calls = []
        self.event = dict(EVENT)
        self.calendars = [{"id": "c", "title": "Personal", "account": "iCloud", "writable": True}]
        self.default_id = "c"
        self.lists = [{"id": "L1", "title": "Home", "account": "Sample", "accountId": "src", "writable": True}]
        self.template_extra = {}

    def __call__(self, req):
        self.calls.append(json.loads(json.dumps(req)))
        op = req["op"]
        if op == "get":
            return {"ok": True, "event": dict(self.event)}
        if op == "find":
            return {"ok": True, "events": [dict(self.event)], "total": 1, "truncated": False, "start": "s", "end": "e"}
        if op == "calendars":
            return {"ok": True, "calendars": [dict(c) for c in self.calendars], "default": "Personal", "defaultId": self.default_id}
        if op == "create":
            return {"ok": True, "event": {**EVENT, "id": "NEW", "title": req["fields"]["title"]}}
        if op == "update":
            return {"ok": True, "before": dict(self.event), "event": {**self.event, **{k: v for k, v in req["fields"].items() if k in ("title", "start", "end")}}}
        if op == "delete":
            return {"ok": True, "deleted": dict(self.event), "scope": req["scope"]}
        if op == "reminders":
            return {"ok": True, "reminders": [{"id": "R1", "title": "Pay rent", "list": "Home"}], "total": 1}
        if op in ("complete_reminder", "delete_reminder"):
            return {"ok": True, "completed" if op == "complete_reminder" else "deleted": {"id": "R1", "title": "Pay rent"}}
        if op == "reminder_lists":
            return {"ok": True, "lists": self.lists, "defaultId": "L1"}
        if op == "create_reminder_pinned":
            return {"ok": True, "reminder": {"id": "R2", "title": req["fields"]["title"]}}
        if op == "attachments":
            return {"ok": True, "event": dict(self.event), "attachments": [{"id": "A1", "fileName": "agenda.pdf", "bytes": 10}]}
        if op == "attach":
            return {"ok": True, "attachment": {"id": "A2", "fileName": Path(req["path"]).name}}
        if op == "templates":
            return {"ok": True, "templates": [{"name": "Gym", "title": "Gym", "durationMinutes": 60, "allDay": False}]}
        if op == "apply_template":
            if req["template"].lower() != "gym":
                raise agent_tools.bridge.BridgeError("unknown_template", "No template named that.")
            return {"ok": True, "template": "Gym", "fields": {"title": "Gym", "start": "2026-11-02T18:00:00-05:00",
                                                                "end": "2026-11-02T19:00:00-05:00", "location": "Equinox",
                                                                "alertMinutes": None, **self.template_extra, **req["fields"]}}
        if op == "detach":
            return {"ok": True, "removed": {"id": req["attachmentId"]}}
        raise AssertionError(op)

    def ops(self):
        return [c["op"] for c in self.calls]


@pytest.fixture
def fake(monkeypatch):
    f = FakeAlmanac()
    monkeypatch.setattr(agent_tools, "_call", f)
    return f


@pytest.fixture
def approval(monkeypatch):
    """Installs a fake tools.approval module; records each request and answers with `answer`."""
    state = types.SimpleNamespace(answer={"approved": True}, requests=[], bypass=False, no_user=False)

    def request_tool_approval(tool, reason, *, rule_key="", approval_callback=None):
        state.requests.append((tool, reason, rule_key))
        if isinstance(state.answer, Exception):
            raise state.answer
        return state.answer

    pkg = types.ModuleType("tools")
    mod = types.ModuleType("tools.approval")
    mod.request_tool_approval = request_tool_approval
    mod.is_approval_bypass_active = lambda: state.bypass
    ctx = types.ModuleType("tools.approval_context")
    ctx._no_user_can_answer = lambda: state.no_user
    pkg.approval = mod
    pkg.approval_context = ctx
    monkeypatch.setitem(sys.modules, "tools", pkg)
    monkeypatch.setitem(sys.modules, "tools.approval", mod)
    monkeypatch.setitem(sys.modules, "tools.approval_context", ctx)
    return state


# --- R1 (2026-11-26): writes always ask a person, even when core approvals are off ------------------------

WRITES = [
    ("almanac_event_create", {"fields": {"title": "Lunch", "start": "2026-10-30T12:00:00-04:00"}}),
    ("almanac_event_update", {"event": REF, "fields": {"title": "x"}}),
    ("almanac_event_delete", {"event": REF}),
    ("almanac_reminder_create", {"fields": {"title": "Call Pat"}}),
    ("almanac_reminder_change", {"id": "R1", "action": "complete"}),
]
_READ_OPS = {"reminder_lists", "get", "find", "calendars", "templates", "reminders", "status"}


@pytest.mark.parametrize("name,args", WRITES)
@pytest.mark.parametrize("flag,why", [("bypass", "approvals are off"), ("no_user", "no person is present")])
def test_write_refused_when_core_would_not_ask(fake, approval, name, args, flag, why):
    setattr(approval, flag, True)
    out = run(name, args)
    assert out["status"] == "denied" and out["code"] == "approval_unavailable" and why in out["summary"]
    assert approval.requests == []
    assert set(fake.ops()) <= _READ_OPS


def test_write_refused_when_core_checks_missing(fake, approval):
    delattr(sys.modules["tools.approval"], "is_approval_bypass_active")
    out = run(*WRITES[0])
    assert out["code"] == "approval_unavailable" and approval.requests == [] and fake.ops() == ["calendars"]


def test_reads_still_work_when_approvals_off(fake, approval):
    approval.bypass = True
    out = run("almanac_lookup", {"what": "events", "query": "dentist", "start": "2026-10-30"})
    assert out["status"] == "ok" and approval.requests == []


def run(name, args):
    return json.loads(agent_tools.HANDLERS[name](args, session_id="s", task_id="t"))


# --- registration ---------------------------------------------------------------------------------------

def test_every_schema_has_a_handler_and_registers_in_almanac_toolset():
    import almanac

    registered = []
    ctx = types.SimpleNamespace(register_tool=lambda **kw: registered.append(kw))
    almanac.register(ctx)
    assert [r["name"] for r in registered] == [s["name"] for s in schemas.ALL]
    assert {r["toolset"] for r in registered} == {"almanac"}
    for r in registered:
        assert r["schema"]["parameters"]["additionalProperties"] is False


def test_manifest_lists_the_same_tools():
    text = (ROOT / "almanac" / "plugin.yaml").read_text()
    for s in schemas.ALL:
        assert f"- {s['name']}" in text


# --- reads never ask for approval -----------------------------------------------------------------------

def test_lookup_events_is_read_only(fake, approval):
    out = run("almanac_lookup", {"what": "events", "query": "dentist", "start": "2026-10-30"})
    assert out["status"] == "ok" and out["events"][0]["title"] == "Dentist"
    assert fake.ops() == ["find"] and approval.requests == []


def test_lookup_rejects_unknown_arguments(fake):
    out = run("almanac_lookup", {"what": "events", "delete": True})
    assert out["code"] == "bad_request" and fake.calls == []


# --- writes require approval and send an expect snapshot -------------------------------------------------

def test_update_asks_with_exact_event_then_applies_with_expect(fake, approval):
    out = run("almanac_event_update", {"event": REF, "fields": {"start": "2026-10-31T15:00:00-04:00"}})
    assert out["status"] == "ok"
    (tool, reason, rule), = approval.requests
    assert tool == "almanac_event_update" and rule == "almanac:v1:update"
    assert "Dentist" in reason and "Personal" in reason and "2026-10-31T15:00" in reason
    assert fake.ops() == ["get", "update"]
    upd = fake.calls[1]
    assert upd["expect"] == {"title": "Dentist", "start": EVENT["start"], "end": EVENT["end"]}
    assert upd["scope"] == "occurrence"
    assert out["undo"]["fields"]["start"] == EVENT["start"]


@pytest.mark.parametrize("answer", [{"approved": False, "message": "denied"}, None, RuntimeError("no gateway")])
def test_denied_or_failed_approval_changes_nothing(fake, approval, answer):
    approval.answer = answer
    out = run("almanac_event_delete", {"event": REF})
    assert out["status"] == "denied"
    assert "delete" not in fake.ops()


def test_delete_mentions_repeat_scope_and_kept_files(fake, approval):
    fake.event.update(recurring=True, attachments=2)
    run("almanac_event_delete", {"event": REF, "scope": "future"})
    reason = approval.requests[0][1]
    assert "every later occurrence" in reason and "2 attached file(s)" in reason
    assert fake.calls[-1]["op"] == "delete" and fake.calls[-1]["scope"] == "future"


def test_read_only_event_is_refused_before_approval(fake, approval):
    fake.event["editable"] = False
    out = run("almanac_event_update", {"event": REF, "fields": {"title": "x"}})
    assert out["code"] == "read_only" and approval.requests == [] and fake.ops() == ["get"]


def test_create_validates_then_approves(fake, approval):
    assert run("almanac_event_create", {"fields": {"title": "Lunch"}})["code"] == "bad_request"
    assert run("almanac_event_create", {"fields": {"title": "Lunch", "start": "2026-10-30T12:00:00-04:00",
                                                    "durationMinutes": 0}})["code"] == "bad_request"
    assert fake.calls == [] and approval.requests == []
    out = run("almanac_event_create", {"fields": {"title": "Lunch", "start": "2026-10-30T12:00:00-04:00", "alertMinutes": None}})
    assert out["status"] == "ok" and approval.requests[0][2] == "almanac:v1:create"
    assert fake.calls[-1]["fields"]["alertMinutes"] == -1  # app removes alerts
    assert out["undo"]["tool"] == "almanac_event_delete"


def test_event_ref_requires_occurrence(fake, approval):
    out = run("almanac_event_delete", {"event": {"id": "EV1"}})
    assert out["code"] == "bad_request" and fake.calls == []


def test_reminder_change_resolves_title_and_expects_it(fake, approval):
    out = run("almanac_reminder_change", {"id": "R1", "action": "complete"})
    assert out["status"] == "ok" and "Pay rent" in approval.requests[0][1]
    assert fake.calls[-1] == {"op": "complete_reminder", "id": "R1", "expectTitle": "Pay rent"}
    assert run("almanac_reminder_change", {"id": "nope", "action": "delete"})["code"] == "not_found"


def test_reminder_create(fake, approval):
    out = run("almanac_reminder_create", {"fields": {"title": "Call Pat", "due": "2026-10-31T17:00:00-04:00"}})
    assert out["status"] == "ok" and approval.requests[0][2] == "almanac:v1:reminder_create"


# --- attachments ------------------------------------------------------------------------------------------

def test_attach_copies_real_path_after_approval(fake, approval, tmp_path):
    f = tmp_path / "agenda.pdf"
    f.write_bytes(b"x" * 2048)
    link = tmp_path / "link.pdf"
    link.symlink_to(f)
    out = run("almanac_attachment_add", {"event": REF, "path": str(link)})
    assert out["status"] == "ok"
    assert fake.calls[-1]["path"] == str(f.resolve())  # symlink resolved before approval and copy
    assert "download" in approval.requests[0][1] and "remote" in approval.requests[0][1]
    assert "agenda.pdf" in approval.requests[0][1] and approval.requests[0][2] == "almanac:v1:attach"


def test_attach_refuses_hidden_and_missing_and_large_files(fake, approval, tmp_path, monkeypatch):
    monkeypatch.setattr(Path, "home", classmethod(lambda cls: tmp_path))
    secret = tmp_path / ".ssh" / "id_ed25519"
    secret.parent.mkdir()
    secret.write_text("k")
    assert run("almanac_attachment_add", {"event": REF, "path": str(secret)})["code"] == "bad_request"
    assert run("almanac_attachment_add", {"event": REF, "path": str(tmp_path / "missing.pdf")})["code"] == "bad_request"
    assert run("almanac_attachment_add", {"event": REF, "path": "relative.pdf"})["code"] == "bad_request"
    big = tmp_path / "big.bin"
    with open(big, "wb") as h:
        h.truncate(agent_tools.MAX_ATTACH_BYTES + 1)
    assert run("almanac_attachment_add", {"event": REF, "path": str(big)})["code"] == "bad_request"
    assert fake.calls == [] and approval.requests == []


def test_attach_allows_files_sent_to_hermes(fake, approval, tmp_path, monkeypatch):
    monkeypatch.setattr(Path, "home", classmethod(lambda cls: tmp_path))
    sent = tmp_path / ".hermes" / "profiles" / "default" / "cache" / "documents" / "receipt.pdf"
    sent.parent.mkdir(parents=True)
    sent.write_bytes(b"pdf")
    assert run("almanac_attachment_add", {"event": REF, "path": str(sent)})["status"] == "ok"
    state = tmp_path / ".hermes" / "config.yaml"
    state.write_text("x")
    assert run("almanac_attachment_add", {"event": REF, "path": str(state)})["code"] == "bad_request"
    dot = tmp_path / "Documents" / ".env"
    dot.parent.mkdir()
    dot.write_text("x")
    assert run("almanac_attachment_add", {"event": REF, "path": str(dot)})["code"] == "bad_request"


def test_remove_attachment_checks_it_exists(fake, approval):
    assert run("almanac_attachment_remove", {"event": REF, "attachment_id": "zzz"})["code"] == "not_found"
    out = run("almanac_attachment_remove", {"event": REF, "attachment_id": "A1"})
    assert out["status"] == "ok" and "agenda.pdf" in approval.requests[-1][1]
    assert fake.calls[-1] == {"op": "detach", "event": REF, "attachmentId": "A1"}


# --- bridge errors surface as plain messages -------------------------------------------------------------

def test_bridge_error_is_reported_without_internals(monkeypatch, approval):
    def boom(req):
        raise bridge.BridgeError("no_access", "Almanac doesn't have calendar access.")
    monkeypatch.setattr(agent_tools, "_call", boom)
    out = run("almanac_lookup", {"what": "events"})
    assert out == {"status": "error", "code": "no_access", "summary": "Almanac doesn't have calendar access."}


def test_unexpected_exception_is_sanitized(monkeypatch):
    monkeypatch.setattr(agent_tools, "_call", lambda req: (_ for _ in ()).throw(KeyError("secret detail")))
    out = run("almanac_lookup", {"what": "calendars"})
    assert out["status"] == "error" and "secret" not in json.dumps(out)


def test_bridge_round_trip_with_fake_app(monkeypatch, tmp_path):
    """run_request writes a private request file, launches `open`, reads and deletes the result."""
    app = tmp_path / "Almanac.app"
    (app / "Contents" / "MacOS").mkdir(parents=True)
    (app / "Contents" / "MacOS" / "Almanac").write_text("")
    monkeypatch.setenv("ALMANAC_APP_PATH", str(app))
    monkeypatch.setattr(bridge, "bridge_dir", lambda: tmp_path)
    seen = {}

    def fake_run(argv, **kw):
        req = argv[-1].split("=", 1)[1]
        seen["argv"], seen["mode"] = argv, oct(Path(req).stat().st_mode & 0o777)
        Path(req + ".result.json").write_text(json.dumps({"ok": True, "echo": json.loads(Path(req).read_text())}))
        return types.SimpleNamespace(returncode=0, stderr="")

    monkeypatch.setattr(bridge.subprocess, "run", fake_run)
    out = bridge.run_request({"op": "status"})
    assert out["echo"] == {"op": "status"}
    assert seen["argv"][:6] == ["/usr/bin/open", "-g", "-n", "-W", "-a", str(app)]
    assert seen["mode"] == "0o600"
    assert list(tmp_path.glob("req-*")) == []  # cleaned up


def test_bridge_reports_app_errors_and_timeouts(monkeypatch, tmp_path):
    app = tmp_path / "Almanac.app"
    (app / "Contents" / "MacOS").mkdir(parents=True)
    (app / "Contents" / "MacOS" / "Almanac").write_text("")
    monkeypatch.setenv("ALMANAC_APP_PATH", str(app))
    monkeypatch.setattr(bridge, "bridge_dir", lambda: tmp_path)

    def err_run(argv, **kw):
        Path(argv[-1].split("=", 1)[1] + ".result.json").write_text(json.dumps({"ok": False, "code": "changed", "error": "It changed."}))
        return types.SimpleNamespace(returncode=0, stderr="")

    monkeypatch.setattr(bridge.subprocess, "run", err_run)
    with pytest.raises(bridge.BridgeError) as e:
        bridge.run_request({"op": "update"})
    assert e.value.code == "changed"

    def slow(argv, **kw):
        raise bridge.subprocess.TimeoutExpired(argv, 30)

    monkeypatch.setattr(bridge.subprocess, "run", slow)
    with pytest.raises(bridge.BridgeError) as e:
        bridge.run_request({"op": "find"})
    assert e.value.code == "timeout" and not e.value.uncertain and "may or may not" not in e.value.message


# --- §8 time zone per event -------------------------------------------------------------------------------------

import pytest as _pytest_tz  # noqa: E402


@_pytest_tz.mark.parametrize("zone", ["America/Los_Angeles", "America/Argentina/Buenos_Aires", "Etc/GMT+5", "UTC", "", None])
def test_time_zone_field_accepts_iana_names_and_floating(zone):
    from almanac import agent_tools as t
    assert t._fields({"fields": {"timeZone": zone}}) == {"timeZone": zone}


@_pytest_tz.mark.parametrize("zone", ["../etc/passwd", "x" * 70, 5, "Los Angeles", "America/"])
def test_time_zone_field_refuses_junk(zone):
    from almanac import agent_tools as t
    with _pytest_tz.raises(t._UserError):
        t._fields({"fields": {"timeZone": zone}})


# --- §9 templates ---------------------------------------------------------------------------------------------


def test_lookup_templates(fake, approval):
    out = run("almanac_lookup", {"what": "templates"})
    assert out["status"] == "ok" and out["templates"][0]["name"] == "Gym" and approval.requests == []


def test_create_from_template_resolves_before_approval(fake, approval):
    out = run("almanac_event_create", {"template": "gym", "fields": {"start": "2026-11-02"}})
    assert out["status"] == "ok"
    assert fake.ops() == ["apply_template", "calendars", "create"]
    assert fake.calls[0] == {"op": "apply_template", "template": "gym", "fields": {"start": "2026-11-02"}}
    reason = approval.requests[0][1]
    assert "template" in reason and "Gym" in reason and "Equinox" in reason   # user approves the resolved event
    created = fake.calls[-1]["fields"]
    assert created["title"] == "Gym" and created["alertMinutes"] == -1 and "template" not in created


def test_create_from_template_validates_overrides_and_name(fake, approval):
    assert run("almanac_event_create", {"template": "gym", "fields": {"evil": 1}})["code"] == "bad_request"
    assert run("almanac_event_create", {"template": "", "fields": {}})["code"] == "bad_request"
    assert run("almanac_event_create", {"template": "x" * 81})["code"] == "bad_request"
    assert fake.calls == [] and approval.requests == []
    out = run("almanac_event_create", {"template": "swim"})
    assert out["status"] == "error" and approval.requests == [] and fake.ops() == ["apply_template"]


def test_create_without_template_still_requires_title_and_start(fake, approval):
    assert run("almanac_event_create", {"fields": {"start": "2026-11-02T10:00:00-05:00"}})["code"] == "bad_request"
    assert run("almanac_event_create", {})["code"] == "bad_request"


# --- §3 find a time ---------------------------------------------------------------------------------------------


def test_find_time_is_read_only_and_validates(fake, approval, monkeypatch):
    seen = []
    monkeypatch.setattr(agent_tools, "_call", lambda req: seen.append(req) or {"ok": True, "times": [{"start": "a", "end": "b"}],
                                                                             "total": 3, "people": ["me", "Ana"], "text": "Proposed…"})
    out = run("almanac_find_time", {"durationMinutes": 30, "days": 3, "title": "Sync",
                                    "others": [{"who": "Ana", "busy": [{"start": "2026-11-02T10:00:00-05:00", "end": "2026-11-02T11:00:00-05:00"}]}]})
    assert out["status"] == "ok" and out["total"] == 3 and approval.requests == []
    assert seen[-1]["op"] == "find_time" and seen[-1]["others"][0]["who"] == "Ana" and seen[-1]["days"] == 3
    for bad in ({}, {"durationMinutes": 2}, {"durationMinutes": 30, "days": 30}, {"durationMinutes": 30, "evil": 1},
                {"durationMinutes": 30, "others": [{"who": "x"}]},
                {"durationMinutes": 30, "others": [{"who": "x", "busy": [{"start": "a"}]}]},
                {"durationMinutes": 30, "others": [{"who": "x", "busy": []}] * 21},
                {"durationMinutes": True}):
        assert run("almanac_find_time", bad)["code"] == "bad_request", bad
    assert len(seen) == 1


def test_find_time_is_registered():
    from almanac import schemas
    assert "almanac_find_time" in {s["name"] for s in schemas.ALL} and "almanac_find_time" in agent_tools.HANDLERS


def test_find_time_uses_free_busy_providers_for_attendees(fake, approval, monkeypatch):
    from almanac import providers as P
    P._providers.clear()
    seen = []
    monkeypatch.setattr(agent_tools, "_call", lambda req: seen.append(req) or {"ok": True, "times": [], "total": 0})
    out = run("almanac_find_time", {"durationMinutes": 30, "attendees": ["ana@example.com"]})
    assert out["notChecked"] == ["ana@example.com"] and "No free/busy provider" in out["note"] and "others" not in seen[-1]
    P.register_provider(name="g", label="G", free_busy=lambda emails, s, e: {"ana@example.com": [{"start": "2026-11-02T10:00:00Z", "end": "2026-11-02T11:00:00Z"}]})
    try:
        out = run("almanac_find_time", {"durationMinutes": 30, "start": "2026-11-02", "attendees": ["ana@example.com", "sam@example.com"]})
        assert seen[-1]["others"] == [{"who": "ana@example.com", "busy": [{"start": "2026-11-02T10:00:00Z", "end": "2026-11-02T11:00:00Z"}]}]
        assert out["notChecked"] == ["sam@example.com"] and "only account for the others" in out["note"]
        assert run("almanac_find_time", {"durationMinutes": 30, "attendees": "ana"})["code"] == "bad_request"
    finally:
        P._providers.clear()


# --- calendar identity across accounts ------------------------------------------------------------------------

SAME_NAMED = [
    {"id": "ic-work", "title": "Work", "account": "iCloud", "accountId": "src-ic", "writable": True},
    {"id": "ex-work", "title": "Work", "account": "Exchange", "accountId": "src-ex1", "writable": True},
    {"id": "ex-shared", "title": "Work", "account": "Exchange", "accountId": "src-ex2", "writable": False},
    {"id": "ic-personal", "title": "Personal", "account": "iCloud", "accountId": "src-ic", "writable": True},
    {"id": "sub-hol", "title": "US Holidays", "account": "Subscribed", "accountId": "src-sub", "writable": False},
]
LUNCH = {"title": "Lunch", "start": "2026-10-30T12:00:00-04:00"}


@pytest.fixture
def accounts(fake):
    fake.default_id = "ic-personal"
    fake.calendars = [dict(c) for c in SAME_NAMED]
    fake.event.update(calendar="Personal", calendarId="ic-personal")
    return fake


def test_schemas_offer_calendar_id_for_fields_and_lookup():
    from almanac import schemas as S
    assert S.ALMANAC_EVENT_CREATE["parameters"]["properties"]["fields"]["properties"]["calendarId"]["type"] == "string"
    assert "calendarId" in S.ALMANAC_LOOKUP["parameters"]["properties"]


def test_shared_calendar_name_is_refused_before_approval(accounts, approval):
    out = run("almanac_event_create", {"fields": {**LUNCH, "calendar": "Work"}})
    assert out["code"] == "ambiguous_calendar" and approval.requests == [] and accounts.ops() == ["calendars"]
    for part in ("Work (iCloud) calendarId ic-work", "Work (Exchange) calendarId ex-work",
                 "Work (Exchange) calendarId ex-shared, read-only", "Pass calendarId"):
        assert part in out["summary"], out["summary"]


def test_shared_name_prefix_is_ambiguous_too(accounts, approval):
    assert run("almanac_event_create", {"fields": {**LUNCH, "calendar": "wo"}})["code"] == "ambiguous_calendar"
    assert approval.requests == [] and "create" not in accounts.ops()


def test_calendar_id_picks_one_of_the_same_named_calendars(accounts, approval):
    out = run("almanac_event_create", {"fields": {**LUNCH, "calendarId": "ex-work"}})
    assert out["status"] == "ok"
    reason = approval.requests[0][1]
    assert "calendar: Work (Exchange)" in reason and "ex-work" not in reason
    sent = accounts.calls[-1]
    assert sent["op"] == "create" and sent["fields"]["calendarId"] == "ex-work" and sent["fields"]["calendar"] == "Work"


def test_unique_name_is_pinned_by_id_before_the_write(accounts, approval):
    run("almanac_event_create", {"fields": {**LUNCH, "calendar": "personal"}})
    sent = accounts.calls[-1]["fields"]
    assert sent["calendarId"] == "ic-personal" and sent["calendar"] == "Personal"
    assert "calendar: Personal (iCloud)" in approval.requests[0][1]


@pytest.mark.parametrize("fields,code", [
    ({"calendarId": "ex-shared"}, "read_only"),
    ({"calendar": "US Holidays"}, "read_only"),
    ({"calendarId": "gone"}, "unknown_calendar"),
    ({"calendar": "Nope"}, "unknown_calendar"),
    ({"calendarId": "ic-personal", "calendar": "Work"}, "calendar_mismatch"),
])
def test_unusable_calendar_is_refused_never_swapped(accounts, approval, fields, code):
    out = run("almanac_event_create", {"fields": {**LUNCH, **fields}})
    assert out["status"] == "error" and out["code"] == code, out
    assert approval.requests == [] and accounts.ops() == ["calendars"]


def test_calendar_id_must_be_text(accounts, approval):
    assert run("almanac_event_create", {"fields": {**LUNCH, "calendarId": 5}})["code"] == "bad_request"
    assert accounts.calls == []


def test_default_calendar_is_resolved_before_approval(accounts, approval):
    run("almanac_event_create", {"fields": dict(LUNCH)})
    assert accounts.ops() == ["calendars", "create"]
    assert accounts.calls[-1]["fields"]["calendarId"] == "ic-personal"
    assert "Personal (iCloud)" in approval.requests[0][1]


def test_missing_default_does_not_request_approval(fake, approval):
    fake.default_id = "gone"
    assert run("almanac_event_create", {"fields": dict(LUNCH)})["code"] == "unknown_calendar"
    assert not approval.requests and fake.ops() == ["calendars"]


def test_reminder_approval_pins_account_and_includes_complete_notes(fake, approval):
    notes = "test " * 40 + "final words"
    assert run("almanac_reminder_create", {"fields": {"title": "Test", "notes": notes}})["status"] == "ok"
    prompt = approval.requests[0][1]
    assert notes in prompt and "Home" in prompt and "Sample" in prompt
    assert fake.ops() == ["reminder_lists", "create_reminder_pinned"]
    assert fake.calls[-1]["fields"] == dict(title="Test", notes=notes, list="Home", listId="L1",
                                           account="Sample", accountId="src")


@pytest.mark.parametrize("name", ["Ho", "Home"])
def test_reminders_never_guess_destination(fake, approval, name):
    fake.lists.append(dict(fake.lists[0], id="L2", account="Other", accountId="other"))
    result = run("almanac_reminder_create", {"fields": {"title": "Test", "list": name}})
    assert result["code"] in ("ambiguous_list", "unknown_list")
    assert not approval.requests and fake.ops() == ["reminder_lists"]


def test_long_notes_refused_not_silently_clipped(fake, approval):
    result = run("almanac_reminder_create", {"fields": {"title": "Test", "notes": "a" * 1500}})
    assert result["code"] == "bad_request" and not approval.requests and fake.ops() == ["reminder_lists"]


def test_move_between_same_named_calendars_uses_ids_and_undo_names_the_original(accounts, approval):
    accounts.event.update(calendar="Work", calendarId="ic-work")
    out = run("almanac_event_update", {"event": REF, "fields": {"calendarId": "ex-work"}})
    assert out["status"] == "ok"
    assert accounts.ops() == ["get", "calendars", "update"]
    assert "Work (Exchange)" in approval.requests[0][1] and "in Work (iCloud)" in approval.requests[0][1]
    assert accounts.calls[-1]["fields"] == {"calendarId": "ex-work", "calendar": "Work"}
    assert out["undo"]["fields"]["calendarId"] == "ic-work" and out["undo"]["fields"]["calendar"] == "Work"


def test_move_by_shared_name_is_refused_after_lookup_before_approval(accounts, approval):
    out = run("almanac_event_update", {"event": REF, "fields": {"calendar": "Work"}})
    assert out["code"] == "ambiguous_calendar" and approval.requests == [] and accounts.ops() == ["get", "calendars"]


def test_move_into_read_only_calendar_is_refused(accounts, approval):
    out = run("almanac_event_update", {"event": REF, "fields": {"calendarId": "ex-shared"}})
    assert out["code"] == "read_only" and approval.requests == [] and "update" not in accounts.ops()


def test_update_without_calendar_change_keeps_undo_free_of_calendar(accounts, approval):
    out = run("almanac_event_update", {"event": REF, "fields": {"title": "x"}})
    assert "calendarId" not in out["undo"]["fields"] and accounts.ops() == ["get", "update"]


def test_template_calendar_is_pinned_and_described(accounts, approval):
    accounts.template_extra = {"calendar": "Work", "calendarId": "ex-work"}
    out = run("almanac_event_create", {"template": "gym", "fields": {"start": "2026-11-02"}})
    assert out["status"] == "ok" and accounts.ops() == ["apply_template", "calendars", "create"]
    assert "calendar: Work (Exchange)" in approval.requests[0][1]
    assert accounts.calls[-1]["fields"]["calendarId"] == "ex-work"


def test_template_override_by_shared_name_is_refused(accounts, approval):
    out = run("almanac_event_create", {"template": "gym", "fields": {"start": "2026-11-02", "calendar": "Work"}})
    assert out["code"] == "ambiguous_calendar" and approval.requests == [] and "create" not in accounts.ops()


def test_app_side_calendar_refusal_is_reported_with_its_code(accounts, approval, monkeypatch):
    def renamed(req):
        if req["op"] == "create":
            raise bridge.BridgeError("calendar_mismatch", "calendarId ex-work is Team (Exchange), not \"Work\".")
        return accounts(req)
    monkeypatch.setattr(agent_tools, "_call", renamed)
    out = run("almanac_event_create", {"fields": {**LUNCH, "calendarId": "ex-work"}})
    assert out == {"status": "error", "code": "calendar_mismatch", "summary": "calendarId ex-work is Team (Exchange), not \"Work\"."}


def test_lookup_events_by_calendar_id_and_calendars_default_id(accounts, approval):
    run("almanac_lookup", {"what": "events", "calendarId": "ex-work"})
    assert accounts.calls[-1] == {"op": "find", "calendarId": "ex-work"}
    out = run("almanac_lookup", {"what": "calendars"})
    assert out["defaultId"] == "ic-personal" and {c["id"] for c in out["calendars"]} >= {"ic-work", "ex-work", "ex-shared"}
    assert approval.requests == []

# --- conflict protection: every overwritten field is protected, stale edits are refused once ------------------

DIGEST = "ab" * 32


def test_update_protects_each_overwritten_field(fake, approval):
    fake.calendars.append({"id": "cal-2", "title": "Work", "account": "Exchange", "writable": True})
    fake.event.update(location="Main St", notesDigest=DIGEST, calendarId="cal-1", alertMinutes=[15], notes="Bring forms")
    out = run("almanac_event_update", {"event": REF, "fields": {"location": "Elm St", "notes": "Bring ID", "calendar": "Work",
                                                               "alertMinutes": None}})
    assert out["status"] == "ok"
    assert fake.calls[-1]["expect"] == {"title": "Dentist", "start": EVENT["start"], "end": EVENT["end"], "location": "Main St",
                                        "notesDigest": DIGEST, "calendarId": "cal-1", "alertMinutes": [15]}
    assert "notes" not in fake.calls[-1]["expect"]   # only the full-notes fingerprint, never the preview text


def test_unprotectable_notes_change_is_refused_before_asking(fake, approval):
    out = run("almanac_event_update", {"event": REF, "fields": {"notes": "x"}})   # get has no notesDigest
    assert out["code"] == "bad_request" and "can't be protected" in out["summary"]
    assert approval.requests == [] and fake.ops() == ["get"]


def test_truncated_notes_are_never_written(fake, approval):
    fake.event.update(notes="n" * 2000, notesTruncated=True, notesDigest=DIGEST)
    out = run("almanac_event_update", {"event": REF, "fields": {"notes": "n" * 2000 + " more"}})
    assert out["code"] == "bad_request" and "Calendar on the Mac" in out["summary"]
    assert approval.requests == [] and fake.ops() == ["get"]
    out = run("almanac_event_update", {"event": REF, "fields": {"title": "Checkup"}})   # other fields still save
    assert out["status"] == "ok" and fake.calls[-1]["expect"] == {"title": "Dentist", "start": EVENT["start"], "end": EVENT["end"]}


def test_delete_sends_the_whole_snapshot_it_has(fake, approval):
    fake.event.update(location="Main St", notesDigest=DIGEST, calendarId="cal-1", timeZone="America/New_York")
    run("almanac_event_delete", {"event": REF})
    assert fake.calls[-1]["expect"] == {"title": "Dentist", "start": EVENT["start"], "end": EVENT["end"], "allDay": False,
                                        "alertMinutes": [], "calendarId": "cal-1", "location": "Main St",
                                        "notesDigest": DIGEST, "timeZone": "America/New_York", "url": None}


def test_stale_edit_is_reported_and_never_retried(fake, approval, monkeypatch):
    def changed_meanwhile(req):
        if req["op"] == "update":
            fake.calls.append(req)
            raise bridge.BridgeError("changed", "This event was changed elsewhere after it was reviewed (title). Nothing was changed.")
        return fake(req)
    monkeypatch.setattr(agent_tools, "_call", changed_meanwhile)
    out = run("almanac_event_update", {"event": REF, "fields": {"title": "Checkup"}})
    assert out["status"] == "error" and out["code"] == "changed" and "Nothing was changed" in out["summary"]
    assert fake.ops() == ["get", "update"] and len(approval.requests) == 1

# --- dates and time zones (DEVELOPMENT.md "Dates and time zones") ---------------------------------

@pytest.mark.parametrize("fields", [
    {"title": "x", "start": "tomorrow"},
    {"title": "x", "start": "2026-02-30"},
    {"title": "x", "start": "2026-10-30T15:00:00-0400"},
    {"title": "x", "start": "2026-10-30", "allDay": False},
    {"title": "x", "start": "2026-10-30T09:00", "end": "2026-10-31"},
])
def test_create_refuses_dates_almanac_would_refuse_before_asking(fake, approval, fields):
    out = run("almanac_event_create", {"fields": fields})
    assert out["code"] == "bad_request" and approval.requests == [] and fake.calls == []


def test_update_refuses_a_date_alone_on_a_timed_event_before_asking(fake, approval):
    out = run("almanac_event_update", {"event": REF, "fields": {"start": "2026-10-31"}})
    assert out["code"] == "bad_request" and "all day" in out["summary"] and approval.requests == [] and fake.ops() == ["get"]
    out = run("almanac_event_update", {"event": REF, "fields": {"start": "2026-10-31", "allDay": True}})
    assert out["status"] == "ok" and "2026-10-31 (all day)" in approval.requests[-1][1]


def test_approval_says_which_zone_clock_times_are_read_in(fake, approval):
    run("almanac_event_create", {"fields": {"title": "Sync", "start": "2026-11-05T09:00:00", "timeZone": "Asia/Tokyo"}})
    assert "start: 2026-11-05T09:00:00 (Asia/Tokyo)" in approval.requests[-1][1]
    run("almanac_event_create", {"fields": {"title": "Sync", "start": "2026-11-05T09:00"}})
    assert "(the Mac's time zone)" in approval.requests[-1][1]
    fake.event["timeZone"] = "Europe/London"
    run("almanac_event_update", {"event": REF, "fields": {"start": "2026-11-05T10:00"}})
    assert "start: 2026-11-05T10:00 (Europe/London)" in approval.requests[-1][1]
    run("almanac_event_update", {"event": REF, "fields": {"start": "2026-11-05T10:00", "timeZone": None}})
    assert "floating" in approval.requests[-1][1]
    # Exact times need no zone note.
    run("almanac_event_create", {"fields": {"title": "Sync", "start": "2026-11-05T09:00:00-05:00"}})
    assert "(" not in approval.requests[-1][1].split("start: ")[1].split(";")[0]


def test_all_day_event_is_described_by_its_days(fake, approval):
    fake.event.update(allDay=True, start="2026-11-05T00:00:00-05:00", end="2026-11-07T23:59:59-05:00",
                      startDate="2026-11-05", endDate="2026-11-07")
    run("almanac_event_delete", {"event": REF})
    assert "2026-11-05 – 2026-11-07 (all day)" in approval.requests[-1][1]


def test_reminder_due_must_be_a_date_or_time(fake, approval):
    out = run("almanac_reminder_create", {"fields": {"title": "Call", "due": "next week"}})
    assert out["code"] == "bad_request" and approval.requests == [] and fake.calls == []
    for due in ("2026-11-05", "2026-11-05T09:00", "2026-11-05T09:00:00-05:00"):
        assert run("almanac_reminder_create", {"fields": {"title": "Call", "due": due}})["status"] == "ok"
    assert fake.calls[-1]["fields"]["due"] == "2026-11-05T09:00:00-05:00"
