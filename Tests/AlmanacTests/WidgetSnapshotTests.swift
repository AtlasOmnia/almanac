import XCTest

/// DEVELOPMENT.md §4 (widget snapshot groundwork).
final class WidgetSnapshotTests: XCTestCase {
    private var cal: Calendar = {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = TimeZone(identifier: "America/New_York")!
        return c
    }()

    private func at(_ d: Int, _ h: Int, _ m: Int = 0) -> Date { cal.date(from: DateComponents(year: 2026, month: 11, day: d, hour: h, minute: m))! }

    private func ev(_ t: String, _ s: Date, _ e: Date, allDay: Bool = false, notes: String? = nil) -> CalEvent {
        CalEvent(itemID: t, externalID: nil, title: t, start: s, end: e, isAllDay: allDay, notes: notes, calendarID: "c")
    }

    private func make(_ events: [CalEvent], _ reminders: [ReminderItem] = [], now: Date) -> WidgetSnapshot {
        WidgetSnapshot.make(events: events, reminders: reminders, color: { _ in "#3B82F6" }, calendarTitle: { _ in "Work" },
                            now: now, calendar: cal)
    }

    func testTodayAndTomorrowOnlySoonestFirstAllDayFirst() {
        let now = at(3, 10)
        let s = make([
            ev("ended", at(3, 8), at(3, 9)),
            ev("now", at(3, 9, 30), at(3, 10, 30)),
            ev("later", at(3, 15), at(3, 16), notes: "https://zoom.us/j/1"),
            ev("tomorrow-allday", at(4, 0), at(5, 0), allDay: true),
            ev("tomorrow", at(4, 9), at(4, 10)),
            ev("day-after", at(5, 9), at(5, 10)),
            ev("today-allday", at(3, 0), at(4, 0), allDay: true),
        ], now: now)
        XCTAssertEqual(s.events.map(\.title), ["today-allday", "now", "later", "tomorrow-allday", "tomorrow"])
        XCTAssertEqual(s.nowOrNext?.title, "now")
        XCTAssertTrue(s.events[2].hasCall)
        XCTAssertEqual(s.day, at(3, 0))
        XCTAssertEqual(s.timeZone, "America/New_York")
    }

    func testCapsAndRemindersOverdueFirst() {
        let now = at(3, 10)
        let many = (0..<20).map { ev("e\($0)", at(3, 11).addingTimeInterval(Double($0) * 600), at(3, 11).addingTimeInterval(Double($0) * 600 + 600)) }
        let r = [
            ReminderItem(id: "a", title: "Today later", due: at(3, 17), dueHasTime: true, listID: "l", colorHex: "#F00"),
            ReminderItem(id: "b", title: "Overdue time", due: at(3, 9), dueHasTime: true, listID: "l", colorHex: "#F00"),
            ReminderItem(id: "c", title: "Yesterday", due: at(2, 0), dueHasTime: false, listID: "l", colorHex: "#F00"),
            ReminderItem(id: "d", title: "Today dateonly", due: at(3, 0), dueHasTime: false, listID: "l", colorHex: "#F00"),
            ReminderItem(id: "e", title: "Tomorrow", due: at(4, 9), dueHasTime: true, listID: "l", colorHex: "#F00"),
            ReminderItem(id: "f", title: "Undated", due: nil, dueHasTime: false, listID: "l", colorHex: "#F00"),
        ]
        let s = make(many, r, now: now)
        XCTAssertEqual(s.events.count, WidgetSnapshot.maxEvents)
        XCTAssertEqual(s.reminders.map(\.title), ["Yesterday", "Overdue time", "Today dateonly", "Today later"])
        XCTAssertEqual(s.reminders.map(\.overdue), [true, true, false, false])
        XCTAssertEqual(s.remindersDueToday, 4)
    }

    func testWriteIsPrivateAtomicAndSkipsNoOps() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("widget-\(UUID())")
        defer { try? FileManager.default.removeItem(at: dir) }
        let url = dir.appendingPathComponent("w/snapshot.json")
        let a = make([ev("x", at(3, 11), at(3, 12))], now: at(3, 10))
        XCTAssertTrue(try a.write(to: url))
        XCTAssertEqual(try FileManager.default.attributesOfItem(atPath: url.path)[.posixPermissions] as? Int, 0o600)
        XCTAssertEqual(try FileManager.default.attributesOfItem(atPath: url.deletingLastPathComponent().path)[.posixPermissions] as? Int, 0o700)
        var b = a
        b.generated = at(3, 10, 5)
        XCTAssertFalse(try b.write(to: url))           // only the timestamp changed
        let c = make([ev("y", at(3, 11), at(3, 12))], now: at(3, 10))
        XCTAssertTrue(try c.write(to: url))
        let back = try WidgetSnapshot.decoder.decode(WidgetSnapshot.self, from: Data(contentsOf: url))
        XCTAssertEqual(back, c)
        XCTAssertEqual(back.version, 1)
    }
}
