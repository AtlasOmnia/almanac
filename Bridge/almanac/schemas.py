"""Tool schemas for the Almanac Hermes tools (DEVELOPMENT.md)."""

_EVENT_REF = {
    "type": "object",
    "description": "The exact event, copied from an almanac_lookup result: its id and occurrence.",
    "properties": {
        "id": {"type": "string"},
        "occurrence": {"type": "string", "description": "Start of this occurrence (ISO 8601), as returned by almanac_lookup."},
    },
    "required": ["id", "occurrence"],
    "additionalProperties": False,
}

_DATE = ("ISO 8601 in the user's local time with offset, e.g. 2026-10-30T15:00:00-04:00; a date alone (2026-10-30) means "
         "all-day, and as an end it is the last day, included.")

_EVENT_FIELDS = {
    "type": "object",
    "properties": {
        "title": {"type": "string", "maxLength": 500},
        "start": {"type": "string", "description": _DATE},
        "end": {"type": "string", "description": _DATE + " Omit to keep the length (update) or use durationMinutes / 1 hour (create)."},
        "durationMinutes": {"type": "integer", "minimum": 1, "maximum": 20160},
        "allDay": {"type": "boolean"},
        "location": {"type": "string", "maxLength": 500, "description": "Empty string clears it."},
        "notes": {"type": "string", "maxLength": 10000, "description": "Replaces the notes; empty string clears them."},
        "url": {"type": "string", "maxLength": 2000},
        "calendar": {"type": "string", "description": "Calendar name (from almanac_lookup what=calendars). Omit for the default. "
                                                      "Refused if it names more than one calendar; then use calendarId."},
        "calendarId": {"type": "string", "maxLength": 200,
                       "description": "Exact calendar id from almanac_lookup what=calendars (several accounts can each "
                                      "have a calendar with the same name). With calendar too, both must name it."},
        "alertMinutes": {"type": ["integer", "null"], "minimum": 0, "maximum": 40320,
                          "description": "Minutes before the start; null removes alerts."},
        "recurrence": {"type": "string", "enum": ["daily", "weekly", "monthly", "yearly"], "description": "Create only."},
        "timeZone": {"type": ["string", "null"], "maxLength": 64,
                     "description": "IANA zone the event happens in, e.g. America/Los_Angeles; start/end without an "
                                    "offset are read in it. null or \"\" = floating (same clock time everywhere). "
                                    "Omit to keep the event's zone (update; offset-less times are read in it) or use "
                                    "the Mac's zone (create). All-day events have no zone."},
    },
    "additionalProperties": False,
}

ALMANAC_LOOKUP = {
    "name": "almanac_lookup",
    "description": (
        "Read the user's calendars, reminders and Almanac file attachments on their Mac (every account Apple Calendar "
        "has: iCloud, Google, Exchange…). Read-only. Use it first to find the exact event (id + occurrence) before any "
        "almanac change tool, and to answer schedule questions. what=events searches a date window (default: today "
        "and the next 7 days) by words in the title, location, notes or attendees."
    ),
    "parameters": {
        "type": "object",
        "properties": {
            "what": {"type": "string", "enum": ["events", "event", "reminders", "calendars", "attachments", "templates"],
                     "description": "events = search; event = full details of one; attachments = files on one event."},
            "query": {"type": "string", "maxLength": 200},
            "start": {"type": "string", "description": _DATE},
            "end": {"type": "string", "description": _DATE},
            "calendar": {"type": "string", "description": "Only this calendar, by name; refused if the name is shared."},
            "calendarId": {"type": "string", "maxLength": 200, "description": "Only this calendar, by id (what=calendars)."},
            "limit": {"type": "integer", "minimum": 1, "maximum": 100},
            "event": _EVENT_REF,
        },
        "required": ["what"],
        "additionalProperties": False,
    },
}

ALMANAC_EVENT_CREATE = {
    "name": "almanac_event_create",
    "description": ("Add an event to the user's calendar (shows in Almanac and Apple Calendar), optionally from one of their "
                    "templates. Needs fields.title and fields.start unless a template is given. Hermes asks the user to approve it."),
    "parameters": {
        "type": "object",
        "properties": {
            "fields": _EVENT_FIELDS,
            "template": {"type": "string", "maxLength": 80,
                         "description": "Name of one of the user's event templates (almanac_lookup what=templates). It fills "
                                        "title, length, place, calendar, alert, notes; fields override it. Give fields.start "
                                        "as a date (template's own time) or date-time."},
        },
        "required": [],
        "additionalProperties": False,
    },
}

ALMANAC_EVENT_UPDATE = {
    "name": "almanac_event_update",
    "description": (
        "Change an existing event: move it, change its length, rename it, change location/notes/calendar/alert. "
        "Only the given fields change. Moving the start without an end keeps the length. Find the event with "
        "almanac_lookup first. Hermes asks the user to approve the exact change."
    ),
    "parameters": {
        "type": "object",
        "properties": {
            "event": _EVENT_REF,
            "fields": _EVENT_FIELDS,
            "scope": {"type": "string", "enum": ["occurrence", "future"],
                      "description": "For repeating events: just this occurrence (default) or this and all later ones."},
        },
        "required": ["event", "fields"],
        "additionalProperties": False,
    },
}

ALMANAC_EVENT_DELETE = {
    "name": "almanac_event_delete",
    "description": "Delete an event. Find it with almanac_lookup first. Hermes asks the user to approve it.",
    "parameters": {
        "type": "object",
        "properties": {
            "event": _EVENT_REF,
            "scope": {"type": "string", "enum": ["occurrence", "future"],
                      "description": "For repeating events: just this occurrence (default) or this and all later ones."},
        },
        "required": ["event"],
        "additionalProperties": False,
    },
}

ALMANAC_REMINDER_CREATE = {
    "name": "almanac_reminder_create",
    "description": "Add a reminder (Apple Reminders; Almanac shows dated ones on the calendar). Hermes asks the user to approve it.",
    "parameters": {
        "type": "object",
        "properties": {
            "fields": {
                "type": "object",
                "properties": {
                    "title": {"type": "string", "maxLength": 500},
                    "due": {"type": "string", "description": _DATE.replace("all-day", "due that day, no time")},
                    "list": {"type": "string", "description": "Exact unique Reminders list name; omit to review the default list."},
                    "notes": {"type": "string", "maxLength": 10000},
                },
                "required": ["title"],
                "additionalProperties": False,
            }
        },
        "required": ["fields"],
        "additionalProperties": False,
    },
}

ALMANAC_REMINDER_CHANGE = {
    "name": "almanac_reminder_change",
    "description": "Complete or delete a reminder (id from almanac_lookup what=reminders). Hermes asks the user to approve it.",
    "parameters": {
        "type": "object",
        "properties": {
            "id": {"type": "string"},
            "action": {"type": "string", "enum": ["complete", "delete"]},
        },
        "required": ["id", "action"],
        "additionalProperties": False,
    },
}

ALMANAC_ATTACHMENT_ADD = {
    "name": "almanac_attachment_add",
    "description": (
        "Attach a file on this Mac to an event. Almanac saves a local copy (25 MB max). Remote Hermes panel users can download it. It "
        "shows in the event's details in Almanac. Use a file the user named or sent. Hermes asks the user to approve it."
    ),
    "parameters": {
        "type": "object",
        "properties": {
            "event": _EVENT_REF,
            "path": {"type": "string", "description": "Absolute path of the file on the Mac.", "maxLength": 1024},
        },
        "required": ["event", "path"],
        "additionalProperties": False,
    },
}

ALMANAC_ATTACHMENT_REMOVE = {
    "name": "almanac_attachment_remove",
    "description": "Remove a file attached to an event (attachment id from almanac_lookup what=attachments). Deletes Almanac's copy. Hermes asks the user to approve it.",
    "parameters": {
        "type": "object",
        "properties": {
            "event": _EVENT_REF,
            "attachment_id": {"type": "string"},
        },
        "required": ["event", "attachment_id"],
        "additionalProperties": False,
    },
}

ALMANAC_FIND_TIME = {
    "name": "almanac_find_time",
    "description": (
        "Suggest meeting times when the user is free (from every calendar on their Mac), within their working hours, "
        "spread across days. Read-only. To include other people, pass their busy times in `others` — e.g. from a "
        "free/busy lookup by another tool. Returns times and ready-to-send text. To hold times, create tentative events "
        "with almanac_event_create."
    ),
    "parameters": {
        "type": "object",
        "properties": {
            "durationMinutes": {"type": "integer", "minimum": 5, "maximum": 480},
            "start": {"type": "string", "description": "First day to search (default today). " + _DATE},
            "days": {"type": "integer", "minimum": 1, "maximum": 14, "description": "Working days to search (default 5)."},
            "includeWeekends": {"type": "boolean"},
            "startHour": {"type": "integer", "minimum": 0, "maximum": 23},
            "endHour": {"type": "integer", "minimum": 1, "maximum": 24},
            "limit": {"type": "integer", "minimum": 1, "maximum": 50},
            "title": {"type": "string", "maxLength": 200, "description": "Used in the suggested text."},
            "attendees": {"type": "array", "maxItems": 20, "items": {"type": "string", "maxLength": 200},
                          "description": "Emails of other people. Their busy times come from installed free/busy "
                                         "provider plugins, if any; the result lists who couldn't be checked."},
            "others": {
                "type": "array", "maxItems": 20,
                "items": {
                    "type": "object",
                    "properties": {
                        "who": {"type": "string", "maxLength": 200},
                        "busy": {"type": "array", "maxItems": 2000, "items": {
                            "type": "object",
                            "properties": {"start": {"type": "string"}, "end": {"type": "string"}},
                            "required": ["start", "end"], "additionalProperties": False}},
                    },
                    "required": ["who", "busy"],
                    "additionalProperties": False,
                },
            },
        },
        "required": ["durationMinutes"],
        "additionalProperties": False,
    },
}

ALL = [
    ALMANAC_LOOKUP, ALMANAC_FIND_TIME, ALMANAC_EVENT_CREATE, ALMANAC_EVENT_UPDATE, ALMANAC_EVENT_DELETE,
    ALMANAC_REMINDER_CREATE, ALMANAC_REMINDER_CHANGE, ALMANAC_ATTACHMENT_ADD, ALMANAC_ATTACHMENT_REMOVE,
]
