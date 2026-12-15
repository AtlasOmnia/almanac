# Almanac for Hermes · plugin 0.4.5

[MIT License](../../LICENSE) · Copyright © 2026 AtlasOmnia

Browse, search, drag and resize events, manage attachments and complete reminders from the Calendar panel. The plugin is optional. Ruby can read the Mac app directly.

1. Build and open [Almanac](../../README.md) first. Check access and calendars in the app. Use a standard Applications folder or point `ALMANAC_APP_PATH` at a trusted app bundle.
2. Use a **private Hermes profile** on the same Mac. From the repository root, replace `PROFILE` with the intended profile name. Review the code and follow normal trust prompts. If admission is refused, stop rather than bypassing the refusal.

```sh
hermes -p PROFILE plugins install "$PWD/Bridge/almanac"
hermes -p PROFILE plugins enable almanac
```

3. Choose **Calendar** in a Hermes desktop client that supports plugin panels. If access is denied, check the Mac app and System Settings → Privacy & Security → Calendars and Reminders. Demo mode does not provide a fake backend to Hermes.
4. For agent edits, use interactive approvals (`approvals.mode: manual` in the profile configuration). Ask “What is on my calendar tomorrow?” or “Propose a 30-minute meeting tomorrow afternoon.” Check the account, time, time zone and recurrence before approving. New events and reminders resolve their destination before approval. Reminder list names must match exactly and uniquely. Review the full notes before confirming; shorten changes too long to display. Use the matching app and plugin from this same source tree. Disabled approvals and unattended sessions are not consent. After a timeout, refresh and check the result before retrying.

Disable with `hermes -p PROFILE plugins disable almanac`. This does not disconnect Ruby, erase history or revoke macOS permissions.

Agent reads can return notes, calendar labels, locations, URLs, reminders and attachment metadata without a write prompt. Agent tools can propose calendar, reminder and attachment changes. Authenticated remote panel users can download full attachments. Panel actions use the authenticated dashboard directly, not the agent approval system. Other plugins can provide meeting links, tasks or availability. None are bundled.

See [Privacy](../../PRIVACY.md) and [Development](../../DEVELOPMENT.md).
