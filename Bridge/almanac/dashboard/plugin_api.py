"""Only expose Calendar panel routes. No phone sync relay."""
from fastapi import APIRouter

router = APIRouter()


def _include_calendar_panel() -> None:
    """Mount the Hermes calendar panel routes (/cal/...) from the sibling module, loaded by file path."""
    import importlib.util
    import sys
    from pathlib import Path

    name = "almanac_calendar_panel_api"
    # Always load fresh: a plugin reload must not keep serving a stale copy.
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name("calendar_api.py"))
    mod = importlib.util.module_from_spec(spec)
    sys.modules[name] = mod
    spec.loader.exec_module(mod)
    sys.modules.pop("almanac_panel_bridge", None)
    router.include_router(mod.router)


_include_calendar_panel()
