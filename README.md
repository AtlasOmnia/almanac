# Almanac

[MIT License](LICENSE) · Copyright © 2026 AtlasOmnia

A Mac calendar for the accounts you already use. See your week, drag an appointment to a new time, add reminders, and plan when to leave. You can use the app on its own, add a Calendar panel to Hermes, or let Ruby read selected sources.

![Moving a sample appointment in the Hermes Calendar panel](docs/calendar-panel.png)

*Hermes Calendar panel with fictional events, rendered in the browser test harness.*

## Install on a Mac

You need macOS 15 or later, on Apple silicon or Intel.

1. Download `Almanac-0.1.0-macos-universal.dmg` from the [Releases page](https://github.com/AtlasOmnia/almanac/releases). Open it and drag Almanac to Applications.
2. Open Almanac. macOS will block it the first time, because this free build isn't signed by an Apple-registered developer or checked by Apple.
3. If you're comfortable with that, open **System Settings → Privacy & Security**, scroll to the message about Almanac and choose **Open Anyway**. Only do this for a copy from this repository. You can also read the code and build it yourself.
4. Choose whether to allow access to Calendars and Reminders. Almanac shows the accounts already set up in **System Settings → Internet Accounts**.

macOS may ask for calendar and reminder access again after you install a new version. There are no automatic updates. To check the download, compare `shasum -a 256` with the checksum on the release page.

## Windows preview

There is a separate native app for 64-bit Windows 10 (1809 or later) and Windows 11. It is not the same as the Mac app: events and reminders stay on that PC, and it does not connect to Google, Outlook or iCloud accounts. It supports repeating events, Windows alerts and read-only calendar links.

See [install and build steps](Windows/README.md). Hermes and Ruby integrations need the Mac app.

## Build and try it

To build it yourself you need macOS 15 or later and Xcode with the macOS SDK. The Mac app uses SwiftUI, AppKit and EventKit. It does not require Hermes, Ruby or a separate server.

1. Open `Almanac.xcodeproj` in Xcode. Choose **Almanac → My Mac** and build. The `Sync` package supplies local edit checks only. It does not run a sync service.
2. To explore sample events first, add `--demo` under **Product → Scheme → Edit Scheme → Run → Arguments** before running. Demo events are in memory. Don't connect an assistant to test demo data: command requests use the Mac's actual calendar, not the open demo window.
3. For regular use, remove `--demo`. Use a trusted copy of `Almanac.app` in `~/Applications` or `/Applications` for automatic discovery. Don't replace a working copy while evaluating this preview. Use **System Settings → Internet Accounts** to add calendar accounts. Verify they appear in Apple Calendar first.
4. Open Almanac and decide separately whether to grant full Calendars and Reminders access. Change either in **System Settings → Privacy & Security**. A changed build identity can require a new permission decision.

Try **⌘L** and type `Lunch with Sam tomorrow 1pm`. Check the preview and calendar before saving. Use **⌘1** for Day, **⌘2** for Week, **⌘T** for Today and **⌘F** to search. In Settings choose an appearance, set working hours or configure travel. Templates and preferences stay on this Mac.

## Choose an integration

| Option | What to do | Access |
|---|---|---|
| Mac app alone | Nothing else to install | View and edit the calendars and reminders you authorize. Changes can sync through the accounts set up in macOS. |
| [Hermes Calendar panel and agent tools](Bridge/almanac/README.md) | Optional plugin on a trusted Hermes host running on this Mac | Read and edit. Agent changes need human approval; actions you take directly in the panel are separate. |
| Ruby for Hermes | In a Ruby build with Almanac support, open **Controls → Choices → Almanac**. Review each source and confirm. The Hermes Calendar plugin is not needed for Ruby. | Read-only Calendar, Reminders and Apple Maps travel estimates. Travel depends on Calendar; turning Calendar off also stops travel. |

Windows and Linux cannot host the native app or the EventKit bridge. A remote Hermes client still depends on the Mac host. The Windows preview does not provide it. This repository does not include a phone relay.

Read [what leaves your Mac](PRIVACY.md) before enabling assistants, travel or weather. See [testing and dependencies](DEVELOPMENT.md) for the offline test workflow.
