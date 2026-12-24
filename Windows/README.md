# Almanac for Windows (preview)

A native calendar for Windows 10 (1809 or later) and Windows 11, 64-bit. Events and reminders are stored on this PC. You can also subscribe to read-only calendar links (ICS).

Repeating events can be changed or deleted for one date, or for that date and all later ones. Alerts for events and timed reminders are Windows notifications, and appear even when Almanac is closed. Almanac schedules them 60 days ahead, so open it at least that often.

It does not connect to Google, Outlook or iCloud accounts.

The source also contains a client for syncing with a Mac. This version does not offer it, because its server is not public.

## Install

1. Download `Almanac-0.1.0-windows-x64-setup.exe` from the [Releases page](https://github.com/AtlasOmnia/almanac/releases) and open it. It installs for your account only and does not need an administrator.
2. Windows may say it protected your PC, because the installer is not signed. If you're comfortable with that, choose **More info → Run anyway**. Only do this for a copy from this repository. You can also read the code and build it yourself.
3. Open **Almanac** from the Start menu.

Remove it in **Settings → Apps**. Your calendar stays in `%LOCALAPPDATA%\Almanac`. Delete that folder to remove your data too.

## Build

Requires the .NET 8 SDK. The installer also needs Inno Setup 6. Run from this folder:

    dotnet build Almanac.sln -c Release -p:Platform=x64
    dotnet test tests/Almanac.Core.Tests -c Release
    dotnet test tests/Almanac.App.Tests -c Release
    powershell -ExecutionPolicy Bypass -File installer/build.ps1

Tests for the unused Mac client contain New York dates, so two of them fail in time zones far from the Americas.

Run `Almanac.App.exe --demo` to try sample events held only in memory, or `--data-root=<folder>` to keep a test calendar apart from your own.
