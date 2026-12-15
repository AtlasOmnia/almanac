"""Synthetic transport only: no EventKit, installed apps or credentials."""
import concurrent.futures
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import threading
import time
import types

import pytest

ROOT = Path(__file__).resolve().parents[1]


@pytest.fixture
def bridge(monkeypatch, tmp_path):
    spec = importlib.util.spec_from_file_location("timeout_bridge_test", ROOT / "bridge.py")
    assert spec is not None and spec.loader is not None
    b = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(b)
    monkeypatch.setattr(b, "app_path", lambda: tmp_path / "Fake.app")
    monkeypatch.setattr(b, "bridge_dir", lambda: tmp_path)
    return b


@pytest.mark.parametrize("payload", [b'{broken', b'\xff', b'[]', b'{}', b'{"ok":1}', b'{"ok":false,"code":[],"error":{}}'])
def test_malformed_reply_is_bridge_error(bridge, monkeypatch, payload):
    calls = []
    def run(argv, **kw):
        calls.append(argv)
        Path(argv[-1].split('=', 1)[1] + '.result.json').write_bytes(payload)
        return types.SimpleNamespace(returncode=0, stderr='')
    monkeypatch.setattr(bridge.subprocess, 'run', run)
    with pytest.raises(bridge.BridgeError) as caught:
        bridge.run_request({'op': 'create'})
    assert caught.value.code == 'bad_result'
    assert caught.value.uncertain is True
    assert len(calls) == 1


@pytest.mark.parametrize('op,uncertain', [('create', True), ('update', True), ('attach', True), ('find', False), ('travel', False), ('apply_template', False)])
def test_timeout_distinguishes_reads_and_writes(bridge, monkeypatch, op, uncertain):
    calls = []
    def run(argv, **kw):
        calls.append(argv)
        raise subprocess.TimeoutExpired(argv, kw['timeout'])
    monkeypatch.setattr(bridge.subprocess, 'run', run)
    with pytest.raises(bridge.BridgeError) as caught:
        bridge.run_request({'op': op})
    assert caught.value.code == 'timeout'
    assert caught.value.uncertain is uncertain
    assert ('may or may not' in caught.value.message) is uncertain
    assert len(calls) == 1


def test_fast_admission_cap_and_release(bridge, monkeypatch):
    entered = threading.Barrier(bridge.MAX_CONCURRENT_REQUESTS + 1)
    release = threading.Event()
    def run(argv, **kw):
        entered.wait(3)
        assert release.wait(3)
        Path(argv[-1].split('=', 1)[1] + '.result.json').write_text('{"ok":true}')
        return types.SimpleNamespace(returncode=0, stderr='')
    monkeypatch.setattr(bridge.subprocess, 'run', run)
    with concurrent.futures.ThreadPoolExecutor(max_workers=bridge.MAX_CONCURRENT_REQUESTS) as pool:
        futures = [pool.submit(bridge.run_request, {'op': 'status'}) for _ in range(bridge.MAX_CONCURRENT_REQUESTS)]
        try:
            entered.wait(3)
            start = time.monotonic()
            with pytest.raises(bridge.BridgeError) as caught:
                bridge.run_request({'op': 'create'})
            assert caught.value.code == 'busy' and not caught.value.uncertain
            assert time.monotonic() - start < .25
        finally:
            release.set()
        assert all(f.result()['ok'] for f in futures)
    monkeypatch.setattr(bridge.subprocess, 'run', lambda argv, **kw: (_ for _ in ()).throw(subprocess.TimeoutExpired(argv, 30)))
    for _ in range(bridge.MAX_CONCURRENT_REQUESTS + 1):
        with pytest.raises(bridge.BridgeError) as caught:
            bridge.run_request({'op': 'find'})
        assert caught.value.code == 'timeout'  # every failure releases its slot


def test_stale_result_cleanup_is_narrow_and_preserves_recent(bridge, monkeypatch, tmp_path):
    stale = tmp_path / ('req-' + 'a' * 32 + '.json.result.json')
    recent = tmp_path / ('req-' + 'b' * 32 + '.json.result.json')
    unrelated = tmp_path / 'private.json'
    target = tmp_path / 'target'
    link = tmp_path / ('req-' + 'c' * 32 + '.json.result.json')
    for p in (stale, recent, unrelated, target):
        p.write_text('keep')
    link.symlink_to(target)
    os.utime(stale, (1, 1))
    os.utime(unrelated, (1, 1))
    monkeypatch.setattr(bridge.subprocess, 'run', lambda argv, **kw: (_ for _ in ()).throw(subprocess.TimeoutExpired(argv, 30)))
    with pytest.raises(bridge.BridgeError):
        bridge.run_request({'op': 'status'})
    assert not stale.exists()
    assert recent.exists() and unrelated.exists() and target.exists() and link.is_symlink()


@pytest.fixture
def client(bridge, monkeypatch):
    from fastapi import FastAPI
    from fastapi.testclient import TestClient
    spec = importlib.util.spec_from_file_location('timeout_calendar_api', ROOT / 'dashboard/calendar_api.py')
    assert spec is not None and spec.loader is not None
    cal = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(cal)
    monkeypatch.setattr(cal, '_bridge', lambda: bridge)
    app = FastAPI()
    app.include_router(cal.router)
    return TestClient(app)


@pytest.mark.parametrize('path', ['/cal/calendars', '/cal/status'])
def test_real_bridge_malformed_json_maps_502(bridge, client, monkeypatch, path):
    def run(argv, **kw):
        Path(argv[-1].split('=', 1)[1] + '.result.json').write_bytes(b'{broken')
        return types.SimpleNamespace(returncode=0, stderr='')
    monkeypatch.setattr(bridge.subprocess, 'run', run)
    response = client.get(path)
    assert response.status_code == 502
    assert response.json()['detail']['code'] == 'bad_result'
    assert not response.json()['detail'].get('uncertain', False)


def test_write_timeout_maps_504_uncertainty_without_replay(bridge, client, monkeypatch):
    calls = []
    def run(argv, **kw):
        calls.append(argv)
        raise subprocess.TimeoutExpired(argv, 30)
    monkeypatch.setattr(bridge.subprocess, 'run', run)
    response = client.post('/cal/events/create', json={'fields': {'title': 'Synthetic', 'start': '2026-12-14'}})
    assert response.status_code == 504 and response.json()['detail']['uncertain'] is True
    assert len(calls) == 1 and 'before retrying' in response.json()['detail']['message']


@pytest.mark.parametrize('path', ['/cal/calendars', '/cal/status', '/cal/travel?id=E&occurrence=2026-12-14'])
def test_capacity_exhausted_maps_fast_503(bridge, client, path):
    for _ in range(bridge.MAX_CONCURRENT_REQUESTS):
        assert bridge._SLOTS.acquire(blocking=False)
    try:
        start = time.monotonic()
        response = client.get(path)
        assert response.status_code == 503 and response.json()['detail']['code'] == 'busy'
        assert time.monotonic() - start < .25
    finally:
        for _ in range(bridge.MAX_CONCURRENT_REQUESTS):
            bridge._SLOTS.release()


def test_multiple_import_identities_share_admission(bridge):
    spec = importlib.util.spec_from_file_location('other_timeout_bridge_import', ROOT / 'bridge.py')
    assert spec is not None and spec.loader is not None
    other = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(other)
    assert other._SLOTS is bridge._SLOTS


@pytest.mark.parametrize('mode,code,uncertain', [('missing', 'no_result', True), ('oserror', 'transport', True),
    ('large', 'too_large', True), ('app_error', 'error', True), ('changed', 'changed', False)])
def test_postdispatch_errors_are_honest_and_never_replayed(bridge, monkeypatch, mode, code, uncertain):
    calls = []
    def run(argv, **kw):
        calls.append(argv)
        p = Path(argv[-1].split('=', 1)[1] + '.result.json')
        if mode == 'oserror':
            raise OSError('synthetic')
        if mode == 'large':
            p.write_bytes(b'x' * (bridge.MAX_RESULT_BYTES + 1))
        if mode in ('app_error', 'changed'):
            p.write_text(json.dumps({'ok': False, 'code': code, 'error': 'synthetic'}))
        return types.SimpleNamespace(returncode=0, stderr='PRIVATE MUST NOT LEAK')
    monkeypatch.setattr(bridge.subprocess, 'run', run)
    with pytest.raises(bridge.BridgeError) as caught:
        bridge.run_request({'op': 'create'})
    assert (caught.value.code, caught.value.uncertain) == (code, uncertain)
    assert len(calls) == 1 and 'PRIVATE' not in caught.value.message


def test_late_result_after_timeout_is_reaped_on_next_request(bridge, monkeypatch, tmp_path):
    result = None
    def run(argv, **kw):
        nonlocal result
        result = Path(argv[-1].split('=', 1)[1] + '.result.json')
        raise subprocess.TimeoutExpired(argv, 30)
    monkeypatch.setattr(bridge.subprocess, 'run', run)
    with pytest.raises(bridge.BridgeError):
        bridge.run_request({'op': 'create'})
    assert result is not None and not result.exists()
    result.write_text('{"ok":true}')  # app commits/publishes after the caller's finally
    os.utime(result, (1, 1))
    with pytest.raises(bridge.BridgeError):
        bridge.run_request({'op': 'status'})
    assert not result.exists() and list(tmp_path.glob('req-*')) == []
