import XCTest

final class Phase1LogicTests: XCTestCase {
    var cal: Calendar = {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = TimeZone(identifier: "America/New_York")!
        return c
    }()

    func date(_ y: Int, _ mo: Int, _ d: Int, _ h: Int = 0, _ mi: Int = 0) -> Date {
        cal.date(from: DateComponents(year: y, month: mo, day: d, hour: h, minute: mi))!
    }

    func ev(_ id: String, _ s: Date, _ e: Date, loc: String? = nil, notes: String? = nil) -> CalEvent {
        CalEvent(itemID: id, externalID: nil, title: id, start: s, end: e, location: loc, notes: notes, calendarID: "c")
    }

    // MARK: drag

    func testSnapToQuarterHour() {
        XCTAssertEqual(DragMath.snappedMinutes(7), 0)
        XCTAssertEqual(DragMath.snappedMinutes(8), 15)
        XCTAssertEqual(DragMath.snappedMinutes(-23), -30)
        XCTAssertEqual(DragMath.snappedMinutes(97), 90)
    }

    func testMoveKeepsDuration() {
        let (s, e) = DragMath.moved(start: date(2030, 3, 4, 10), end: date(2030, 3, 4, 11, 30), minutes: 45, days: 2, calendar: cal)
        XCTAssertEqual(s, date(2030, 3, 6, 10, 45))
        XCTAssertEqual(e, date(2030, 3, 6, 12, 15))
    }

    func testMoveAcrossDSTKeepsWallClock() {
        // US DST starts 2030-03-10; moving 9:00 by +1 day stays 9:00 local
        let (s, _) = DragMath.moved(start: date(2030, 3, 9, 9), end: date(2030, 3, 9, 10), minutes: 0, days: 1, calendar: cal)
        XCTAssertEqual(cal.component(.hour, from: s), 9)
    }

    func testResizeHasMinimum() {
        let s = date(2030, 3, 4, 10)
        XCTAssertEqual(DragMath.resized(start: s, end: s.addingTimeInterval(3600), minutes: -90), s.addingTimeInterval(900))
        XCTAssertEqual(DragMath.resized(start: s, end: s.addingTimeInterval(3600), minutes: 30), s.addingTimeInterval(5400))
    }

    func testMoveToDayKeepsTime() {
        let (s, e) = DragMath.movedToDay(start: date(2030, 3, 4, 14, 15), end: date(2030, 3, 4, 15), day: date(2030, 3, 20), calendar: cal)
        XCTAssertEqual(s, date(2030, 3, 20, 14, 15))
        XCTAssertEqual(e, date(2030, 3, 20, 15))
    }

    // MARK: travel

    func testVirtualLocationsSkipTravel() {
        XCTAssertFalse(TravelPlanner.needsTravel(ev("a", date(2030, 1, 1, 9), date(2030, 1, 1, 10), loc: "Zoom")))
        XCTAssertFalse(TravelPlanner.needsTravel(ev("b", date(2030, 1, 1, 9), date(2030, 1, 1, 10), loc: "https://meet.google.com/x")))
        XCTAssertFalse(TravelPlanner.needsTravel(ev("c", date(2030, 1, 1, 9), date(2030, 1, 1, 10))))
        XCTAssertTrue(TravelPlanner.needsTravel(ev("d", date(2030, 1, 1, 9), date(2030, 1, 1, 10), loc: "Nobu Palo Alto")))
    }

    func testOriginIsPreviousLocationOrHome() {
        let morning = ev("m", date(2030, 1, 1, 9), date(2030, 1, 1, 11), loc: "Office")
        let lunch = ev("l", date(2030, 1, 1, 12), date(2030, 1, 1, 13), loc: "Cafe")
        let evening = ev("e", date(2030, 1, 1, 19), date(2030, 1, 1, 20), loc: "Theater")
        let day = [morning, lunch, evening]
        XCTAssertEqual(TravelPlanner.origin(for: morning, dayEvents: day, home: "Home St"), "Home St")
        XCTAssertEqual(TravelPlanner.origin(for: lunch, dayEvents: day, home: "Home St"), "Office")
        // gap > 3h since lunch → from home
        XCTAssertEqual(TravelPlanner.origin(for: evening, dayEvents: day, home: "Home St"), "Home St")
        XCTAssertNil(TravelPlanner.origin(for: morning, dayEvents: day, home: ""))
    }

    func testLeaveBy() {
        let e = ev("x", date(2030, 1, 1, 12, 30), date(2030, 1, 1, 13), loc: "Cafe")
        XCTAssertEqual(TravelPlanner.leaveBy(e, minutes: 25), date(2030, 1, 1, 12, 5))
    }

    // MARK: ics

    func testInvitationContents() {
        let ics = ICS.invitation(uid: "abc@x", title: "Lunch, then walk; ok", start: date(2030, 3, 4, 12), end: date(2030, 3, 4, 13),
                                 allDay: false, location: "Joe's", notes: "Line 1\nLine 2", url: nil,
                                 organizerName: "Taylor", organizerEmail: "me@example.com",
                                 attendees: ["sam@example.com", "not-an-email"], now: date(2030, 3, 1))
        XCTAssertTrue(ics.hasPrefix("BEGIN:VCALENDAR\r\n"))
        XCTAssertTrue(ics.contains("METHOD:REQUEST\r\n"))
        XCTAssertTrue(ics.contains("DTSTART:20300304T170000Z\r\n"))     // 12:00 EST = 17:00 UTC
        XCTAssertTrue(ics.contains("SUMMARY:Lunch\\, then walk\\; ok\r\n"))
        XCTAssertTrue(ics.contains("DESCRIPTION:Line 1\\nLine 2\r\n"))
        XCTAssertTrue(ics.contains("ORGANIZER;CN=\"Taylor\":mailto:me@example.com"))
        XCTAssertTrue(ics.replacingOccurrences(of: "\r\n ", with: "").contains("ATTENDEE;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:sam@example.com"))
        XCTAssertFalse(ics.contains("not-an-email"))
        XCTAssertTrue(ics.hasSuffix("END:VCALENDAR\r\n"))
    }

    func testAllDayInvitationUsesExclusiveEndDate() {
        let ics = ICS.invitation(uid: "d@x", title: "Offsite", start: date(2030, 3, 4), end: date(2030, 3, 6).addingTimeInterval(-1),
                                 allDay: true, location: nil, notes: nil, url: nil, organizerName: nil, organizerEmail: nil,
                                 attendees: [], calendar: cal)
        XCTAssertTrue(ics.contains("DTSTART;VALUE=DATE:20300304"))
        XCTAssertTrue(ics.contains("DTEND;VALUE=DATE:20300306"))
    }

    func testLineFolding() {
        let folded = ICS.fold("DESCRIPTION:" + String(repeating: "é", count: 60))
        for line in folded.components(separatedBy: "\r\n") {
            XCTAssertLessThanOrEqual(line.utf8.count, 75)
        }
    }
}
