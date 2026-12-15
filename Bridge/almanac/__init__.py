"""Almanac plugin: calendar panel (dashboard routes, see dashboard/manifest.json) plus calendar tools.

Tools read and change the user's calendars, reminders and Almanac file attachments through the Almanac
Mac app's headless command mode. Every change goes through Hermes core approval first.
"""

from .agent_tools import HANDLERS
from .schemas import ALL


def register(ctx):
    for schema in ALL:
        ctx.register_tool(name=schema["name"], schema=schema, handler=HANDLERS[schema["name"]], toolset="almanac")
