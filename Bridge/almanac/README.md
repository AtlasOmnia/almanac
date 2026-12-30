# Almanac for Hermes

See and change your Mac's calendar from Hermes. You get a **Calendar** page, and your agent gets tools to look things up and propose changes.

![Moving a sample appointment in the Hermes Calendar panel](https://raw.githubusercontent.com/AtlasOmnia/almanac/main/docs/calendar-panel.png)

*Calendar page with made-up events, shown in a test page outside Hermes.*

## What you need

- **Hermes 1.0.0 or later, running on a Mac** with macOS 15 or later. Windows and Linux can't host this plugin, but Hermes Desktop on another computer can use it through that Mac.
- **The free Almanac app on the same Mac.** The plugin does nothing without it. Hermes does not install it for you.

## Install

1. Download `Almanac-0.1.0-macos-universal.dmg` from the [Almanac release page](https://github.com/AtlasOmnia/almanac/releases/tag/v0.1.0) and drag Almanac to Applications.
2. Open Almanac. macOS blocks it the first time, because this free build isn't signed by an Apple-registered developer or checked by Apple. If you're comfortable with that, choose **System Settings → Privacy & Security → Open Anyway**. You can also [build it from source](https://github.com/AtlasOmnia/almanac#build-and-try-it).
3. Allow access to Calendars and Reminders, and check that your calendars appear in the app.
4. Install the plugin:

   ```sh
   hermes plugins install AtlasOmnia/almanac/Bridge/almanac --enable
   ```

5. In Hermes Desktop, open **Capabilities → Plugins**, find Almanac and switch on **Desktop**. **Calendar** then appears in the sidebar.

Each Hermes agent has its own plugins. To add Almanac to another agent, use `hermes -p <agent> plugins install …`.

If Almanac isn't in an Applications folder, set `ALMANAC_APP_PATH` to the app. If Hermes says access is denied, check **System Settings → Privacy & Security → Calendars** and **Reminders**.

## Use it

On the Calendar page you can browse, search, add, drag and resize events, manage attached files and complete reminders.

You can also ask your agent:

- "What is on my calendar tomorrow?"
- "Find 30 minutes on Thursday afternoon."
- "Propose a dentist appointment on Friday at 10."

## Who approves changes

- **Your agent:** Hermes asks you before the agent adds, changes or deletes anything. If you answer **Always** or **for this session**, later changes of that same kind go through without asking.
- **When nobody can answer:** agent changes are refused if approvals are off, and in scheduled jobs and other unattended runs.
- **You, on the Calendar page:** changes you make yourself don't go through agent approval. Moving, deleting and completing ask you to confirm. Saving the event form does not ask again.
- **After a timeout:** reload and check before trying again. The change may already have been made.

## What it can read and share

- **Every calendar and reminder list the Almanac app can see**, including synced work calendars. Hiding a calendar in the app does not hide it from Hermes. This can include notes, locations, links, attendees and the names of attached files.
- **Your model provider** receives whatever the agent reads. Reading does not ask for approval.
- **Changes sync** through your calendar accounts, and may reach other people invited to an event.
- **Anyone signed in to your Hermes** can use the Calendar page, including downloading attached files.
- **Files:** with your approval, the agent can attach a file of up to 25 MB from this Mac. Almanac keeps its own copy in `~/Library/Application Support/Almanac`, unencrypted.
- **Network:** the plugin contacts no outside service itself. Almanac may send addresses to Apple Maps when you ask for travel times.
- **How it works:** each request starts the Almanac app in the background with macOS `open`, and passes a short-lived private file. There is no telemetry and no self-updater.
- **Other plugins** you have enabled can add meeting links, tasks or availability. None are included.

Read [what Almanac reads and shares](https://github.com/AtlasOmnia/almanac/blob/main/PRIVACY.md) for the full list.

## Turn it off

Run `hermes plugins disable almanac`. This keeps your calendar data and does not remove the app's macOS permissions.

[Report a problem](https://github.com/AtlasOmnia/almanac/issues) · [Development](https://github.com/AtlasOmnia/almanac/blob/main/DEVELOPMENT.md) · [Changes](CHANGELOG.md) · [MIT License](LICENSE), © 2026 AtlasOmnia
