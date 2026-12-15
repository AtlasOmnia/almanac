"""One bounded Almanac command. Never replay a dispatched request.

The 25 s command watchdog is below this 30 s server deadline; desktop callers
allow at least 45 s. Killing `open` does NOT prove the app did not commit a write.
"""
from __future__ import annotations

import json
import os
import re
import subprocess
import sys
import threading
import time
import types
import uuid
from pathlib import Path

TIMEOUT_SECONDS = 30
MAX_RESULT_BYTES = 2_000_000
MAX_CONCURRENT_REQUESTS = 4
# Dashboard loads this file by path; agent tools import it as a package. Share
# admission across both module identities in this interpreter, not per importer.
_STATE_KEY = "_almanac_admission:" + str(Path(__file__).resolve())
_STATE = sys.modules.setdefault(_STATE_KEY, types.ModuleType(_STATE_KEY))
_SLOTS = _STATE.__dict__.setdefault("slots", threading.BoundedSemaphore(MAX_CONCURRENT_REQUESTS))
STALE_SECONDS = 300
_REQUEST_FILE = re.compile(r"req-[0-9a-f]{32}\.json(?:\.result\.json)?\Z")
READ_OPS = frozenset({"status", "reminder_lists", "calendars", "find", "get", "find_time", "search", "templates", "apply_template",
                      "reminders", "attachments", "attachment_file", "travel"})
_DEFINITE_FAILURES = frozenset({"bad_request", "changed", "no_access", "not_found", "read_only", "busy",
                               "unknown_calendar", "ambiguous_calendar", "calendar_mismatch"})
UNCERTAIN_MESSAGE = "The change may or may not have been made; reload and check its outcome before retrying. Do not repeat it automatically."


class BridgeError(Exception):
    """A short user-presentable failure, including dispatch certainty."""
    def __init__(self, code: str, message: str, *, uncertain: bool = False):
        super().__init__(message)
        self.code = code
        self.message = message
        self.uncertain = uncertain


def bridge_dir() -> Path:
    d = Path.home() / "Library" / "Application Support" / "Almanac" / "HermesBridge"
    d.mkdir(parents=True, exist_ok=True)
    os.chmod(d, 0o700)
    return d


def app_path() -> Path | None:
    override = os.environ.get("ALMANAC_APP_PATH", "").strip()
    candidates = [Path(override)] if override else []
    candidates += [Path.home() / "Applications" / "Almanac.app", Path("/Applications/Almanac.app")]
    for c in candidates:
        if (c / "Contents" / "MacOS" / "Almanac").exists():
            return c
    return None


def _clean_stale(directory: Path) -> None:
    """Late results can arrive after finally. Reap only old, owned protocol names.

    Five minutes exceeds every command deadline; never touch symlinks or unrelated files.
    This is opportunistic (on the next request), not a background service.
    """
    cutoff = time.time() - STALE_SECONDS
    for p in directory.iterdir():
        if not _REQUEST_FILE.fullmatch(p.name):
            continue
        try:
            st = p.lstat()
            if not p.is_symlink() and p.is_file() and st.st_mtime < cutoff and st.st_uid == os.getuid():
                p.unlink()
        except OSError:
            pass


def run_request(request: dict) -> dict:
    """Return one app reply, or fail without retry. Admission never queues."""
    if not _SLOTS.acquire(blocking=False):
        raise BridgeError("busy", "Almanac is busy. No command was sent; try again shortly.")
    try:
        return _run_request(request)
    finally:
        _SLOTS.release()


def _run_request(request: dict) -> dict:
    app = app_path()
    if app is None:
        raise BridgeError("not_installed", "Almanac isn't installed in ~/Applications or /Applications on this Mac.")
    directory = bridge_dir()
    _clean_stale(directory)
    req_file = directory / f"req-{uuid.uuid4().hex}.json"
    res_file = Path(str(req_file) + ".result.json")
    dispatched = False
    write = request.get("op") not in READ_OPS  # unknown operations fail conservatively
    try:
        fd = os.open(req_file, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            json.dump(request, f)
        try:
            dispatched = True
            subprocess.run(
                ["/usr/bin/open", "-g", "-n", "-W", "-a", str(app), "--args", f"--hermes-command={req_file}"],
                capture_output=True, text=True, timeout=TIMEOUT_SECONDS, check=False,
            )
        except subprocess.TimeoutExpired as exc:
            raise BridgeError("timeout", "Almanac didn't answer within 30 seconds.") from exc
        if not res_file.exists():
            raise BridgeError("no_result", "Almanac exited without a result.")
        if res_file.stat().st_size > MAX_RESULT_BYTES:
            raise BridgeError("too_large", "Almanac's answer was too large; narrow the search.")
        try:
            result = json.loads(res_file.read_text(encoding="utf-8"))
        except (ValueError, UnicodeError) as exc:
            raise BridgeError("bad_result", "Almanac returned an unreadable answer.") from exc
        if not isinstance(result, dict) or type(result.get("ok")) is not bool:
            raise BridgeError("bad_result", "Almanac returned an unexpected answer.")
        if not result["ok"]:
            if not isinstance(result.get("code"), str) or not isinstance(result.get("error"), str):
                raise BridgeError("bad_result", "Almanac returned an unexpected error.")
            raise BridgeError(result["code"], result["error"])
        return result
    except BridgeError as exc:
        if dispatched and write and exc.code not in _DEFINITE_FAILURES:
            raise BridgeError(exc.code, f"{exc.message} {UNCERTAIN_MESSAGE}", uncertain=True) from exc
        raise
    except OSError as exc:
        uncertain = dispatched and write
        message = "Almanac's command transport failed."
        if uncertain:
            message += " " + UNCERTAIN_MESSAGE
        raise BridgeError("transport", message, uncertain=uncertain) from exc
    finally:
        for p in (req_file, res_file):
            try:
                p.unlink()
            except FileNotFoundError:
                pass
