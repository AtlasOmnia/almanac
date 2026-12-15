import XCTest

final class ParserTests: XCTestCase {
    let cal = Calendar.current
    func parse(_ s: String) -> ParsedItem { NaturalLanguageParser().parse(s) }

    func testLunchWithPersonDayTimeAndPlace() throws {
        let p = parse("Lunch with Sam Friday 1pm at Joe's")
        XCTAssertEqual(p.kind, .event)
        XCTAssertEqual(p.title, "Lunch")
        XCTAssertEqual(p.attendees, ["Sam"])
        XCTAssertEqual(p.location, "Joe's")
        let s = try XCTUnwrap(p.start)
        XCTAssertEqual(cal.component(.weekday, from: s), 6)
        XCTAssertEqual(cal.component(.hour, from: s), 13)
        XCTAssertFalse(p.isAllDay)
        XCTAssertEqual(try XCTUnwrap(p.end).timeIntervalSince(s), 3600)
    }

    func testDateOnlyIsAllDay() throws {
        let p = parse("Dentist tomorrow")
        XCTAssertEqual(p.title, "Dentist")
        XCTAssertTrue(p.isAllDay)
        let tomorrow = cal.date(byAdding: .day, value: 1, to: cal.startOfDay(for: Date()))!
        XCTAssertEqual(p.start, tomorrow)
    }

    func testReminder() throws {
        let p = parse("remind me to call mom tomorrow at 5pm")
        XCTAssertEqual(p.kind, .reminder)
        XCTAssertEqual(p.title, "call mom")
        let s = try XCTUnwrap(p.start)
        XCTAssertEqual(cal.component(.hour, from: s), 17)
        XCTAssertTrue(cal.isDateInTomorrow(s))
    }

    func testRecurrenceCalendarAlertDuration() throws {
        let p = parse("Team sync every monday 10am for 30 minutes #work alert 15 min")
        XCTAssertEqual(p.title, "Team sync")
        XCTAssertEqual(p.recurrence, .weekly)
        XCTAssertEqual(p.calendarHint, "work")
        XCTAssertEqual(p.alertMinutes, 15)
        let s = try XCTUnwrap(p.start)
        XCTAssertEqual(cal.component(.weekday, from: s), 2)
        XCTAssertEqual(cal.component(.hour, from: s), 10)
        XCTAssertEqual(try XCTUnwrap(p.end).timeIntervalSince(s), 1800)
    }

    func testBareHourAssumesAfternoon() throws {
        let p = parse("Gym tomorrow at 6")
        XCTAssertEqual(p.title, "Gym")
        XCTAssertEqual(cal.component(.hour, from: try XCTUnwrap(p.start)), 18)
    }

    func testNoDateDefaultsToNextHour() throws {
        let p = parse("Project kickoff")
        XCTAssertEqual(p.title, "Project kickoff")
        let s = try XCTUnwrap(p.start)
        XCTAssertGreaterThan(s, Date())
        XCTAssertEqual(cal.component(.minute, from: s), 0)
        XCTAssertFalse(p.isAllDay)
    }

    func testDailyWithMinutes() throws {
        let p = parse("Standup daily 9:30am")
        XCTAssertEqual(p.title, "Standup")
        XCTAssertEqual(p.recurrence, .daily)
        let s = try XCTUnwrap(p.start)
        XCTAssertEqual(cal.component(.hour, from: s), 9)
        XCTAssertEqual(cal.component(.minute, from: s), 30)
    }

    func testPlaceBeforePeople() throws {
        let p = parse("Dinner at Nobu with Alex and Priya 7pm")
        XCTAssertEqual(p.title, "Dinner")
        XCTAssertEqual(p.location, "Nobu")
        XCTAssertEqual(p.attendees, ["Alex", "Priya"])
        XCTAssertEqual(cal.component(.hour, from: try XCTUnwrap(p.start)), 19)
    }

    func testURLIsExtracted() {
        let p = parse("Design review tomorrow 2pm https://meet.google.com/abc-defg-hij")
        XCTAssertEqual(p.title, "Design review")
        XCTAssertEqual(p.url?.host, "meet.google.com")
    }

    func testForcedReminderWithoutDate() {
        let p = NaturalLanguageParser().parse("Buy milk", as: .reminder)
        XCTAssertEqual(p.kind, .reminder)
        XCTAssertEqual(p.title, "Buy milk")
        XCTAssertNil(p.start)
    }
}

final class LogicTests: XCTestCase {
    var cal: Calendar = {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = TimeZone(identifier: "America/New_York")!
        return c
    }()

    func at(_ day: Date, _ h: Int, _ m: Int = 0) -> Date {
        cal.date(bySettingHour: h, minute: m, second: 0, of: day)!
    }

    func testFreeSlots() {
        let day = cal.date(from: DateComponents(year: 2030, month: 3, day: 4))!
        let busy = [DateInterval(start: at(day, 10), end: at(day, 11)),
                    DateInterval(start: at(day, 13), end: at(day, 14, 30)),
                    DateInterval(start: at(day, 16, 50), end: at(day, 17))]
        let slots = Availability.freeSlots(busy: busy, days: [day], startHour: 9, endHour: 17,
                                           minimumMinutes: 30, now: at(day, 0), calendar: cal)
        XCTAssertEqual(slots, [FreeSlot(start: at(day, 9), end: at(day, 10)),
                               FreeSlot(start: at(day, 11), end: at(day, 13)),
                               FreeSlot(start: at(day, 14, 30), end: at(day, 16, 50))])
    }

    func testFreeSlotsStartAfterNowRoundedToQuarter() {
        let day = cal.date(from: DateComponents(year: 2030, month: 3, day: 4))!
        let slots = Availability.freeSlots(busy: [], days: [day], startHour: 9, endHour: 17,
                                           minimumMinutes: 30, now: at(day, 10, 7), calendar: cal)
        XCTAssertEqual(slots.first?.start, at(day, 10, 15))
    }

    func testOverlapLayout() {
        let r = EventLayout.columns(for: [(0, 60), (30, 90), (60, 120), (200, 260)])
        XCTAssertEqual(r[0], LayoutSlot(column: 0, columnCount: 2))
        XCTAssertEqual(r[1], LayoutSlot(column: 1, columnCount: 2))
        XCTAssertEqual(r[2], LayoutSlot(column: 0, columnCount: 2))
        XCTAssertEqual(r[3], LayoutSlot(column: 0, columnCount: 1))
    }

    func testConferencingDetection() {
        XCTAssertEqual(Conferencing.detect(in: [nil, "Join: https://us02web.zoom.us/j/123456?pwd=abc"])?.service, "Zoom")
        XCTAssertEqual(Conferencing.detect(in: ["https://teams.microsoft.com/l/meetup-join/xyz"])?.service, "Microsoft Teams")
        XCTAssertEqual(Conferencing.detect(in: ["meet.google.com/abc-defg-hij"])?.service, "Google Meet")
        XCTAssertNil(Conferencing.detect(in: ["https://example.com/zoom.us"]))
    }

    func testMonthGridIs42Days() {
        let grid = Calendar.current.monthGrid(for: Date())
        XCTAssertEqual(grid.count, 42)
        XCTAssertEqual(Calendar.current.component(.weekday, from: grid[0]), Calendar.current.firstWeekday)
    }
}
