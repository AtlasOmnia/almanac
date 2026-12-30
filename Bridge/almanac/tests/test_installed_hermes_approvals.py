"""R1: actual installed Hermes gate, disposable state, synthetic calendar only.

Run with the installed Hermes venv; no Hermes launcher, model or service is used.
Each case gets a scrubbed subprocess so the existing fake-core unit fixtures and
import-time YOLO snapshot cannot affect this integration test. Override
ALMANAC_APPROVAL_HERMES_SOURCE to select another already-installed source tree.
"""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys

import pytest

SOURCE = Path(os.environ.get("ALMANAC_APPROVAL_HERMES_SOURCE", str(Path.home() / ".hermes/hermes-agent")))
BRIDGE = Path(__file__).resolve().parents[2]
CLONE = BRIDGE.parent
SCRATCH = CLONE / "build" / "approval-scratch"
EVIDENCE = CLONE / "build" / "approval-evidence"
MARKER = "ALMANAC_APPROVAL_RESULT="
CASES = (
    "stdin-deny", "stdin-eof", "callback-deny", "callback-error", "once-then-deny",
    "mode-off", "process-yolo", "session-yolo", "single-query", "cron",
    "webhook", "msgraph-webhook", "api-server", "headless",
)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


@pytest.mark.parametrize("case", CASES)
def test_installed_approval_flow(case, tmp_path):
    if not tmp_path.resolve().is_relative_to((CLONE / "build").resolve()):
        pytest.skip("Use the clone-local --basetemp in DEVELOPMENT.md for isolated approval tests")
    assert (SOURCE / "approval" / "gate.py").is_file(), "Installed Hermes source required"
    # HOME is outside ~/.hermes: named-profile and shared-root discovery cannot
    # resolve this disposable environment onto the running user's profile.
    home = tmp_path / "home"
    home.mkdir(parents=True)
    SCRATCH.mkdir(parents=True, exist_ok=True)
    env = {
        "HOME": str(home), "PATH": "/usr/bin:/bin", "LANG": "en_US.UTF-8",
        "TMPDIR": str(SCRATCH), "PYTHONDONTWRITEBYTECODE": "1",
        "HERMES_HOME": str(home / "hermes"), "HERMES_KANBAN_HOME": str(home / "kanban"),
        "HERMES_GATEWAY_LOCK_DIR": str(home / "locks"),
        "HERMES_RUNTIME_DIR": str(home / "runtime-never-bootstrapped"),
        "HERMES_SESSION_KEY": "synthetic-approval-r1", "HERMES_LANGUAGE": "en",
        "HERMES_INTERACTIVE": "0" if case == "headless" else "1",
    }
    if case == "process-yolo":
        env["HERMES_YOLO_MODE"] = "1"
    if case == "single-query":
        env["HERMES_SINGLE_QUERY_SESSION"] = "1"
    if case == "cron":
        env["HERMES_CRON_SESSION"] = "1"
    if case in ("webhook", "msgraph-webhook", "api-server"):
        env["HERMES_SESSION_PLATFORM"] = case.replace("-", "_")
        env["HERMES_GATEWAY_SESSION"] = "1"
        env["HERMES_EXEC_ASK"] = "1"
    before = {name: digest(SOURCE / name) for name in (
        "approval/gate.py", "approval/context.py", "approval/prompt.py")}
    answers = "o\nd\n" if case == "once-then-deny" else "d\n" * 8 if case == "stdin-deny" else ""
    proc = subprocess.run(
        [sys.executable, "-B", str(Path(__file__).resolve()), "--probe", case, str(SOURCE)],
        input=answers, text=True, capture_output=True, env=env, cwd=CLONE, timeout=40,
    )
    EVIDENCE.mkdir(parents=True, exist_ok=True)
    (EVIDENCE / f"{case}.log").write_text(proc.stdout + "\nSTDERR:\n" + proc.stderr)
    assert proc.returncode == 0, proc.stdout + proc.stderr
    results = [json.loads(line[len(MARKER):]) for line in proc.stdout.splitlines() if line.startswith(MARKER)]
    assert len(results) == 1, proc.stdout + proc.stderr
    result = results[0]
    assert result["violations"] == []
    assert result["config_unchanged"]
    assert result["session_grants"] == 0 and result["permanent_grants"] == 0
    assert result["gate_source"] == str((SOURCE / "approval" / "gate.py").resolve())
    if case == "once-then-deny":
        assert [r["status"] for r in result["outputs"]] == ["ok", "denied"]
        assert result["write_ops"] == ["create"]
        assert proc.stdout.count("<almanac_event_create> (plugin approval rule)") == 2
    else:
        expected = "approval_unavailable" if case in {
            "mode-off", "process-yolo", "session-yolo", "single-query", "cron",
            "webhook", "msgraph-webhook", "api-server",
        } else "approval_denied"
        assert len(result["outputs"]) == 8
        assert all(r["status"] == "denied" and r["code"] == expected for r in result["outputs"]), result
        assert result["write_ops"] == []
    if case in ("stdin-deny", "stdin-eof"):
        assert "[o]nce" in proc.stdout and "[d]eny" in proc.stdout, proc.stdout
        assert "SYNTHETIC R1" in proc.stdout
        assert proc.stdout.count("(plugin approval rule)") == 8
    if case.startswith("callback-"):
        assert len(result["prompts"]) == 8
        assert all("SYNTHETIC R1" in p["reason"] for p in result["prompts"])
    assert result["read_status"] == "ok"
    assert before == {name: digest(SOURCE / name) for name in before}
    (EVIDENCE / f"{case}.json").write_text(json.dumps(result, indent=2) + "\n")


def probe(case, source):
    """Only fake bridge.run_request; every approval decision remains installed code."""
    import inspect
    import socket

    home = Path(os.environ["HOME"]).resolve()
    scratch = Path(os.environ["TMPDIR"]).resolve()
    violations = []

    def allowed(path):
        p = Path(os.fsdecode(path)).resolve()
        return p == home or home in p.parents or p == scratch or scratch in p.parents

    def refuse(event, detail):
        violations.append([event, str(detail)])
        raise RuntimeError(f"Offline isolation refused {event}: {detail}")

    def audit(event, args):
        if event == "open":
            path, mode, flags = args
            if not isinstance(path, int) and (
                (mode and any(c in mode for c in "wax+")) or
                (isinstance(flags, int) and flags & (os.O_WRONLY | os.O_RDWR | os.O_CREAT | os.O_TRUNC))
            ) and not allowed(path):
                refuse(event, path)
        elif event in {"os.mkdir", "os.remove", "os.rmdir", "os.chmod", "os.rename", "os.link", "os.symlink"}:
            for path in args[:2] if event in {"os.rename", "os.link", "os.symlink"} else args[:1]:
                if not isinstance(path, int) and not allowed(path):
                    refuse(event, path)
        elif event == "socket.bind":
            # urllib3's import-time IPv6 capability check binds then closes a
            # loopback socket. No listen or connection is permitted/needed.
            address = args[1]
            if not isinstance(address, tuple) or address[0] not in {"127.0.0.1", "::1"}:
                refuse(event, args)
        elif event in {"socket.connect", "socket.getaddrinfo", "subprocess.Popen", "os.system", "os.posix_spawn"}:
            refuse(event, args)

    sys.addaudithook(audit)

    def no_listen(*args, **kwargs):
        refuse("socket.listen", "network service creation is forbidden")

    socket.socket.listen = no_listen
    hermes_home = Path(os.environ["HERMES_HOME"])
    hermes_home.mkdir(parents=True)
    config = hermes_home / "config.yaml"
    # This is a standard synthetic fixture, not a user's profile configuration.
    config.write_text(json.dumps({
        "approvals": {"mode": "off" if case == "mode-off" else "manual", "timeout": 2,
                      "cron_mode": "approve", "single_query_mode": "approve", "unattended_mode": "approve"},
        "command_allowlist": [], "plugins": {"enabled": []},
        "memory": {"memory_enabled": False}, "curator": {"enabled": False},
    }))
    config_before = config.read_bytes()
    attachment = home / "synthetic-agenda.txt"
    attachment.write_text("SYNTHETIC R1 attachment; no personal data\n")
    sys.path[:0] = [str(source), str(BRIDGE)]
    from tools import approval, approval_context
    from almanac import agent_tools, bridge
    assert approval.__name__ == "approval.gate"
    assert approval_context.__name__ == "approval.context"
    assert Path(inspect.getsourcefile(approval.request_tool_approval)).resolve() == source / "approval" / "gate.py"
    prompts = []
    if case.startswith("callback-"):
        from tools.terminal_tool import set_approval_callback

        def callback(command, reason, **kwargs):
            prompts.append({"command": command, "reason": reason, "options": kwargs})
            if case == "callback-error":
                raise RuntimeError("SYNTHETIC R1 disconnected approval UI")
            return "deny"

        set_approval_callback(callback)
    if case == "session-yolo":
        approval.enable_session_yolo("synthetic-approval-r1")
        assert approval.is_approval_bypass_active()
    if case == "mode-off":
        assert approval_context._get_approval_mode() == "off"
    if case == "process-yolo":
        assert approval._YOLO_MODE_FROZEN and approval.is_approval_bypass_active()
    if case in {"single-query", "cron", "webhook", "msgraph-webhook", "api-server"}:
        assert approval_context._no_user_can_answer()

    event = {"id": "SYNTHETIC-E1", "occurrence": "2026-12-20T10:00:00-05:00",
             "title": "SYNTHETIC R1 event", "start": "2026-12-20T10:00:00-05:00",
             "end": "2026-12-20T11:00:00-05:00", "editable": True, "allDay": False,
             "calendar": "SYNTHETIC R1 calendar", "attachments": 1}
    calls = []
    read_ops = {"reminder_lists", "get", "find", "calendars", "reminders", "attachments"}

    def fake_transport(request):
        req = json.loads(json.dumps(request))
        calls.append(req)
        op = req["op"]
        if op == "get":
            return {"ok": True, "event": dict(event)}
        if op == "calendars":
            return {"ok": True, "calendars": [{"id": "SYNTHETIC-C1", "title": "SYNTHETIC R1 calendar", "account": "Sample", "writable": True}],
                    "defaultId": "SYNTHETIC-C1"}
        if op == "reminder_lists":
            return {"ok": True, "lists": [{"id": "L1", "title": "Fixture", "account": "Sample",
                                           "accountId": "A1", "writable": True}], "defaultId": "L1"}
        if op == "reminders":
            return {"ok": True, "reminders": [{"id": "SYNTHETIC-R1", "title": "SYNTHETIC R1 reminder", "list": "Fixture"}]}
        if op == "attachments":
            return {"ok": True, "event": dict(event), "attachments": [{"id": "SYNTHETIC-A1", "fileName": "SYNTHETIC R1 agenda.txt"}]}
        if op == "find":
            return {"ok": True, "events": [dict(event)], "total": 1}
        # Positive control can only create an in-memory synthetic event once.
        assert case == "once-then-deny" and op == "create", req
        return {"ok": True, "event": {**event, **req["fields"]}}

    bridge.run_request = fake_transport
    ref = {k: event[k] for k in ("id", "occurrence")}
    create = ("almanac_event_create", {"fields": {"title": "SYNTHETIC R1 new event", "start": event["start"]}})
    actions = [
        create,
        ("almanac_event_update", {"event": ref, "fields": {"title": "SYNTHETIC R1 changed"}}),
        ("almanac_event_delete", {"event": ref}),
        ("almanac_reminder_create", {"fields": {"title": "SYNTHETIC R1 new reminder"}}),
        ("almanac_reminder_change", {"id": "SYNTHETIC-R1", "action": "complete"}),
        ("almanac_reminder_change", {"id": "SYNTHETIC-R1", "action": "delete"}),
        ("almanac_attachment_add", {"event": ref, "path": str(attachment)}),
        ("almanac_attachment_remove", {"event": ref, "attachment_id": "SYNTHETIC-A1"}),
    ]
    if case == "once-then-deny":
        actions = [create, create]
    outputs = [json.loads(agent_tools.HANDLERS[name](args)) for name, args in actions]
    read = json.loads(agent_tools.almanac_lookup({"what": "events"}))
    result = {
        "case": case, "gate_source": inspect.getsourcefile(approval.request_tool_approval),
        "outputs": outputs, "prompts": prompts, "calls": calls,
        "write_ops": [r["op"] for r in calls if r["op"] not in read_ops],
        "read_status": read["status"], "violations": violations,
        "config_unchanged": config.read_bytes() == config_before,
        "session_grants": sum(len(v) for v in approval._session_approved.values()),
        "permanent_grants": len(approval._permanent_approved) + sum(len(v) for v in approval._permanent_approved_by_home.values()),
    }
    print(MARKER + json.dumps(result), flush=True)


if __name__ == "__main__":
    assert sys.argv[1] == "--probe"
    probe(sys.argv[2], Path(sys.argv[3]).resolve())
