"""Provider extension points (DEVELOPMENT.md)."""

import sys
import types

import pytest

from almanac import providers as P


@pytest.fixture(autouse=True)
def clean():
    P._providers.clear()
    P._discovered.clear()
    yield
    P._providers.clear()
    P._discovered.clear()
    for k in [k for k in sys.modules if k.startswith("hermes_plugins.testprov")]:
        del sys.modules[k]


def test_register_validates():
    with pytest.raises(ValueError):
        P.register_provider(name="Bad Name", label="x", list_tasks=lambda s, e: [])
    with pytest.raises(ValueError):
        P.register_provider(name="x", label="", list_tasks=lambda s, e: [])
    with pytest.raises(ValueError):
        P.register_provider(name="x", label="X")                      # no capability
    with pytest.raises(ValueError):
        P.register_provider(name="x", label="X", complete_task=lambda i: None)   # complete without list
    with pytest.raises(ValueError):
        P.register_provider(name="x", label="X", free_busy="not callable")
    p = P.register_provider(name="zoom", label="Zoom", create_meeting_link=lambda e: {"url": "https://z/1"})
    assert p.kinds == ("meeting_link",) and P.list_providers() == [{"name": "zoom", "label": "Zoom", "kinds": ["meeting_link"]}]
    assert P.list_providers("tasks") == []
    assert P.unregister_provider("zoom") and P.list_providers() == []


def test_meeting_link_validation_and_errors():
    P.register_provider(name="good", label="Good", create_meeting_link=lambda e: {"url": "https://meet/" + e["title"], "notes": "PIN 1"})
    P.register_provider(name="http", label="Http", create_meeting_link=lambda e: {"url": "http://insecure"})
    P.register_provider(name="boom", label="Boom", create_meeting_link=lambda e: 1 / 0)
    assert P.create_meeting_link("good", {"title": "x"}) == {"url": "https://meet/x", "provider": "good", "notes": "PIN 1"}
    for name, code in (("http", "provider_failed"), ("boom", "provider_failed"), ("nope", "unknown_provider")):
        with pytest.raises(P.ProviderError) as e:
            P.create_meeting_link(name, {"title": "x"})
        assert e.value.code == code
        assert "ZeroDivision" not in e.value.message or name == "boom"   # only the exception type, no details


def test_tasks_merge_sort_cap_and_isolate_failures():
    P.register_provider(name="a", label="A", list_tasks=lambda s, e: [
        {"id": "1", "title": "Later", "due": "2026-11-05"}, {"id": "2", "title": "No due"},
        {"title": "missing id"}, "junk", {"id": "3", "title": "x" * 900, "url": "https://t/3"}])
    P.register_provider(name="b", label="B", list_tasks=lambda s, e: [{"id": "9", "title": "Sooner", "due": "2026-11-01", "done": 1}],
                        complete_task=lambda i: None)
    P.register_provider(name="c", label="C", list_tasks=lambda s, e: (_ for _ in ()).throw(RuntimeError("secret")))
    r = P.list_tasks("2026-11-01", "2026-11-08")
    assert [t["title"][:6] for t in r["tasks"]] == ["Sooner", "Later", "No due", "xxxxxx"]
    assert len(r["tasks"][3]["title"]) == 500 and r["tasks"][0]["done"] is True and r["tasks"][0]["canComplete"] is True
    assert r["errors"] == {"c": "C failed: RuntimeError."}
    assert P.list_tasks("s", "e", names=["b"])["tasks"][0]["id"] == "9"
    with pytest.raises(P.ProviderError) as e:
        P.complete_task("a", "1")
    assert e.value.code == "not_supported"
    P.complete_task("b", "9")


def test_free_busy_only_requested_people():
    P.register_provider(name="g", label="Google", free_busy=lambda emails, s, e: {
        "ANA@example.com": [{"start": "2026-11-02T10:00:00Z", "end": "2026-11-02T11:00:00Z"}, {"start": 1}],
        "stranger@example.com": [{"start": "a", "end": "b"}]})
    r = P.free_busy(["ana@example.com", "sam@example.com", "not-an-email"], "2026-11-02", "2026-11-09")
    assert r["people"] == [{"who": "ana@example.com", "busy": [{"start": "2026-11-02T10:00:00Z", "end": "2026-11-02T11:00:00Z"}]}]
    assert r["unknown"] == ["sam@example.com"]


def test_declared_providers_are_discovered_from_loaded_plugins_only():
    mod = types.ModuleType("hermes_plugins.testprov")
    mod.ALMANAC_PROVIDERS = [{"name": "todo", "label": "Todo", "list_tasks": lambda s, e: [{"id": "1", "title": "T"}]},
                             {"name": "BROKEN", "label": "x"}, "junk"]
    sys.modules["hermes_plugins.testprov"] = mod
    sub = types.ModuleType("hermes_plugins.testprov.inner")      # submodules are ignored
    sub.ALMANAC_PROVIDERS = [{"name": "inner", "label": "Inner", "list_tasks": lambda s, e: []}]
    sys.modules["hermes_plugins.testprov.inner"] = sub
    assert [p["name"] for p in P.list_providers()] == ["todo"]
    assert P.list_tasks("s", "e")["tasks"][0]["title"] == "T"
    del sys.modules["hermes_plugins.testprov"]   # plugin unloaded: still registered until replaced, by design
    assert [p["name"] for p in P.list_providers()] == ["todo"]
