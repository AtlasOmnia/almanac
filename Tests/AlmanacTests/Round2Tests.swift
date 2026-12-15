import XCTest

/// DEVELOPMENT.md "Tests every platform adds".
final class Round2Tests: XCTestCase {
    private var cal: Calendar = {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = TimeZone(identifier: "America/New_York")!
        c.firstWeekday = 1
        return c
    }()

    private func date(_ y: Int, _ m: Int, _ d: Int, _ h: Int = 0, _ min: Int = 0) -> Date {
        cal.date(from: DateComponents(year: y, month: m, day: d, hour: h, minute: min))!
    }

    // MARK: §1 resize

    func testResizeZoneIsBottomTenPoints() {
        XCTAssertEqual(ResizeHandle.zoneHeight(blockHeight: 60), 10)
        XCTAssertTrue(ResizeHandle.isInZone(y: 51, blockHeight: 60))
        XCTAssertTrue(ResizeHandle.isInZone(y: 60, blockHeight: 60))
        XCTAssertFalse(ResizeHandle.isInZone(y: 49, blockHeight: 60))
        XCTAssertFalse(ResizeHandle.isInZone(y: 61, blockHeight: 60))
    }

    func testResizeZoneOnShortBlocksIsAtLeastSix() {
        XCTAssertEqual(ResizeHandle.zoneHeight(blockHeight: 12), 6)
        XCTAssertEqual(ResizeHandle.zoneHeight(blockHeight: 19.5), 6.5, accuracy: 0.001)
        XCTAssertTrue(ResizeHandle.isInZone(y: 7, blockHeight: 12))
        XCTAssertFalse(ResizeHandle.isInZone(y: 5, blockHeight: 12))
    }

    func testResizeChangesEndOnlyWithSnapAndMinimum() {
        let s = date(2026, 10, 29, 10), e = date(2026, 10, 29, 11)
        // hour = 60 pt; +37 pt ≈ 37 min → snaps to 30 min
        XCTAssertEqual(ResizeHandle.newEnd(start: s, end: e, deltaPoints: 37, hourHeight: 60), date(2026, 10, 29, 11, 30))
        // +52 pt → 45 min
        XCTAssertEqual(ResizeHandle.newEnd(start: s, end: e, deltaPoints: 52, hourHeight: 60), date(2026, 10, 29, 11, 45))
        // dragging far up never goes below 15 minutes
        XCTAssertEqual(ResizeHandle.newEnd(start: s, end: e, deltaPoints: -500, hourHeight: 60), date(2026, 10, 29, 10, 15))
        // tiny drags snap to no change
        XCTAssertEqual(ResizeHandle.newEnd(start: s, end: e, deltaPoints: 5, hourHeight: 60), e)
    }

    func testNoHandleForReadOnlyAllDayOrContinuingEvents() {
        XCTAssertTrue(ResizeHandle.allowed(editable: true, isAllDay: false, continuesAfter: false))
        XCTAssertFalse(ResizeHandle.allowed(editable: false, isAllDay: false, continuesAfter: false))
        XCTAssertFalse(ResizeHandle.allowed(editable: true, isAllDay: true, continuesAfter: false))
        XCTAssertFalse(ResizeHandle.allowed(editable: true, isAllDay: false, continuesAfter: true))
    }

    // MARK: §2 reminders on the calendar

    private func reminder(_ id: String, _ due: Date?, timed: Bool) -> ReminderItem {
        ReminderItem(id: id, title: id, due: due, dueHasTime: timed, listID: "l", colorHex: "#F59E0B")
    }

    func testReminderPlacement() {
        let now = date(2026, 10, 29, 12)
        let days = (0..<7).map { cal.date(byAdding: .day, value: $0, to: date(2026, 10, 25))! }
        let rs = [
            reminder("timed", date(2026, 10, 30, 17, 30), timed: true),
            reminder("dated", date(2026, 10, 31), timed: false),
            reminder("overdue-day", date(2026, 10, 20), timed: false),
            reminder("overdue-time", date(2026, 10, 29, 9), timed: true),
            reminder("undated", nil, timed: false),
            reminder("next-month", date(2026, 11, 20, 9), timed: true),
        ]
        let p = ReminderPlacement.place(rs, days: days, now: now, calendar: cal)
        let byID = Dictionary(uniqueKeysWithValues: p.map { ($0.id, $0) })
        XCTAssertEqual(byID["timed"]?.slot, .timed(minuteOfDay: 17 * 60 + 30))
        XCTAssertEqual(byID["timed"]?.day, date(2026, 10, 30))
        XCTAssertEqual(byID["dated"]?.slot, .allDay)
        XCTAssertEqual(byID["dated"]?.day, date(2026, 10, 31))
        // overdue ones go to today's all-day row, flagged
        for id in ["overdue-day", "overdue-time"] {
            XCTAssertEqual(byID[id]?.day, date(2026, 10, 29), id)
            XCTAssertEqual(byID[id]?.slot, .allDay, id)
            XCTAssertEqual(byID[id]?.overdue, true, id)
        }
        XCTAssertNil(byID["undated"])
        XCTAssertNil(byID["next-month"])
        XCTAssertEqual(p.count, 4)
    }

    func testOverdueHiddenWhenTodayNotVisibleAndToggleOff() {
        let now = date(2026, 10, 29, 12)
        let nextWeek = (0..<7).map { cal.date(byAdding: .day, value: $0, to: date(2026, 11, 1))! }
        let rs = [reminder("late", date(2026, 10, 1), timed: false), reminder("soon", date(2026, 11, 2, 8), timed: true)]
        XCTAssertEqual(ReminderPlacement.place(rs, days: nextWeek, now: now, calendar: cal).map(\.id), ["soon"])
        XCTAssertTrue(ReminderPlacement.place(rs, days: nextWeek, now: now, enabled: false, calendar: cal).isEmpty)
    }

    func testReminderChipsJoinOverlapLayout() {
        // an event 17:00–18:00 and a reminder chip at 17:30 (30 min) share the slot side by side
        let slots = EventLayout.columns(for: [(1020, 1080), (1050, 1080)])
        XCTAssertEqual(slots.map(\.columnCount), [2, 2])
        XCTAssertNotEqual(slots[0].column, slots[1].column)
    }

    // MARK: §3 1–14 day view

    func testDayCountIsClampedToOneThroughFourteen() {
        XCTAssertEqual(DaySpan.clamp(0), 1)
        XCTAssertEqual(DaySpan.clamp(15), 14)
        XCTAssertEqual(DaySpan.clamp(9), 9)
        XCTAssertEqual(DaySpan.days(from: date(2026, 10, 29), count: 99, calendar: cal).count, 14)
    }

    func testDaysStartAtSelectedDateAndStepByN() {
        let d = DaySpan.days(from: date(2026, 10, 29, 15), count: 10, calendar: cal)
        XCTAssertEqual(d.first, date(2026, 10, 29))
        XCTAssertEqual(d.last, date(2026, 11, 7))   // crosses the DST change on Nov 1 cleanly
        XCTAssertEqual(DaySpan.step(date(2026, 10, 29), count: 10, direction: 1, calendar: cal), date(2026, 11, 8))
        XCTAssertEqual(DaySpan.step(date(2026, 10, 29), count: 3, direction: -1, calendar: cal), date(2026, 10, 26))
    }

    func testColumnsScrollBelowMinimumWidth() {
        let fit = DaySpan.columnWidth(available: 1000, count: 7, minimum: 80)
        XCTAssertFalse(fit.scrolls)
        XCTAssertEqual(fit.width, 1000 / 7, accuracy: 0.001)
        let wide = DaySpan.columnWidth(available: 900, count: 14, minimum: 80)
        XCTAssertTrue(wide.scrolls)
        XCTAssertEqual(wide.width, 80)
    }

    // MARK: §4 attachments

    private func tempDir() throws -> URL {
        let u = FileManager.default.temporaryDirectory.appendingPathComponent("almanac-att-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: u, withIntermediateDirectories: true)
        addTeardownBlock { try? FileManager.default.removeItem(at: u) }
        return u
    }

    private func file(_ dir: URL, _ name: String, bytes: Int = 100) throws -> URL {
        let u = dir.appendingPathComponent(name)
        try Data(repeating: 7, count: bytes).write(to: u)
        return u
    }

    func testAddListRemoveRoundTripAndRestart() throws {
        let tmp = try tempDir()
        let src = try tempDir()
        let store = AttachmentStore(root: tmp.appendingPathComponent("A"))
        let r = try store.add(file: try file(src, "Agenda.pdf"), to: "event-1")
        XCTAssertEqual(r.fileName, "Agenda.pdf")
        XCTAssertEqual(r.byteCount, 100)
        XCTAssertTrue(FileManager.default.fileExists(atPath: store.url(of: r, eventKey: "event-1").path))
        // survives a restart
        let reopened = AttachmentStore(root: tmp.appendingPathComponent("A"))
        XCTAssertEqual(reopened.list("event-1").map(\.fileName), ["Agenda.pdf"])
        try reopened.remove(r, from: "event-1")
        XCTAssertTrue(reopened.list("event-1").isEmpty)
        XCTAssertFalse(FileManager.default.fileExists(atPath: reopened.url(of: r, eventKey: "event-1").path))
        XCTAssertTrue(AttachmentStore(root: tmp.appendingPathComponent("A")).list("event-1").isEmpty)
    }

    func testCollisionsGetNumberedNames() throws {
        let store = AttachmentStore(root: try tempDir())
        let src = try tempDir()
        let f = try file(src, "notes.txt")
        let names = try (0..<3).map { _ in try store.add(file: f, to: "e").fileName }
        XCTAssertEqual(names, ["notes.txt", "notes (2).txt", "notes (3).txt"])
    }

    func testSanitizeNames() {
        XCTAssertEqual(AttachmentStore.sanitize("../../etc/passwd"), "-..-etc-passwd")
        XCTAssertEqual(AttachmentStore.sanitize(".hidden"), "hidden")
        XCTAssertEqual(AttachmentStore.sanitize("a\\b:c.txt"), "a-b-c.txt")
        XCTAssertEqual(AttachmentStore.sanitize("..."), "file")
        let long = String(repeating: "x", count: 200) + ".jpeg"
        let s = AttachmentStore.sanitize(long)
        XCTAssertEqual(s.count, 120)
        XCTAssertTrue(s.hasSuffix(".jpeg"))
    }

    func testSizeLimit() throws {
        let store = AttachmentStore(root: try tempDir())
        let src = try tempDir()
        let big = src.appendingPathComponent("big.bin")
        FileManager.default.createFile(atPath: big.path, contents: nil)
        let h = try FileHandle(forWritingTo: big)
        try h.truncate(atOffset: UInt64(AttachmentStore.maxBytes + 1))
        try h.close()
        XCTAssertThrowsError(try store.add(file: big, to: "e")) { err in
            guard case AttachmentError.tooLarge = err else { return XCTFail("\(err)") }
        }
        XCTAssertTrue(store.list("e").isEmpty)
    }

    func testFolderIsHashedKeyAndSeriesShareIt() throws {
        let root = try tempDir()
        let store = AttachmentStore(root: root)
        XCTAssertEqual(AttachmentStore.folderName(for: "abc"),
                       "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
        // a recurring series uses one key (no occurrence date), so every occurrence lists the same files
        let src = try tempDir()
        try store.add(file: try file(src, "a.txt"), to: "series-uid")
        XCTAssertEqual(store.folder(for: "series-uid").lastPathComponent, AttachmentStore.folderName(for: "series-uid"))
        XCTAssertEqual(store.list("series-uid").count, 1)
    }

    func testRemoveAllDeletesFolder() throws {
        let store = AttachmentStore(root: try tempDir())
        let src = try tempDir()
        try store.add(file: try file(src, "a.txt"), to: "e")
        try store.add(file: try file(src, "b.txt"), to: "e")
        try store.removeAll(for: "e")
        XCTAssertTrue(store.list("e").isEmpty)
        XCTAssertFalse(FileManager.default.fileExists(atPath: store.folder(for: "e").path))
    }
}
