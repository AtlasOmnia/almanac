import Foundation

/// Writes WidgetSnapshot for the live app (not demo, not Hermes headless runs).
/// Location: ~/Library/Application Support/Almanac/Widget/snapshot.json (moves into an App Group container once a
/// signed widget extension exists).
@MainActor enum WidgetSnapshotWriter {
    static var url: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Almanac/Widget/snapshot.json")
    }

    static func make(store: CalendarStore, now: Date = Date()) -> WidgetSnapshot {
        let cal = Calendar.current
        let today = cal.startOfDay(for: now)
        let events = store.events(from: today, to: cal.date(byAdding: .day, value: 2, to: today)!)
        return WidgetSnapshot.make(events: events, reminders: store.reminders, color: store.colorHex(for:),
                                   calendarTitle: { store.calendarInfo($0)?.title ?? "" }, now: now,
                                   accessGranted: store.eventAccess)
    }

    static func update(store: CalendarStore, to target: URL? = nil) {
        guard target != nil || (!store.isDemo && SmokeTest.outputDir == nil) else { return }
        do { try make(store: store).write(to: target ?? url) } catch { /* best effort; widgets are optional */ }
    }
}
