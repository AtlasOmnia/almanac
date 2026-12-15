import XCTest

/// DEVELOPMENT.md §1 (search) and §7 (list view).
final class SearchListTests: XCTestCase {
    private var cal: Calendar = {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = TimeZone(identifier: "America/New_York")!
        return c
    }()

    private func date(_ y: Int, _ m: Int, _ d: Int, _ h: Int = 0, _ min: Int = 0) -> Date {
        cal.date(from: DateComponents(year: y, month: m, day: d, hour: h, minute: min))!
    }

    private func ev(_ title: String, _ s: Date, _ e: Date, allDay: Bool = false) -> CalEvent {
        CalEvent(itemID: title, externalID: nil, title: title, start: s, end: e, isAllDay: allDay, calendarID: "c")
    }

    // MARK: search — shared fixture

    func testSharedSearchCases() throws {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().appendingPathComponent("Sync/fixtures/search-cases.json")
        let root = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
        let events = try XCTUnwrap(root["events"] as? [String: [String: Any]])
        let cases = try XCTUnwrap(root["cases"] as? [[String: Any]])
        XCTAssertGreaterThanOrEqual(cases.count, 16)
        let now = Date()
        for c in cases {
            let q = SearchQuery(try XCTUnwrap(c["query"] as? String))
            let expected = Set(try XCTUnwrap(c["matches"] as? [String]))
            var got = Set<String>()
            for (key, f) in events {
                var e = ev(f["title"] as! String, now, now.addingTimeInterval(3600))
                e.location = f["location"] as? String
                e.notes = f["notes"] as? String
                e.attendees = f["attendees"] as? [String] ?? []
                if q.matches(e, calendarTitle: f["calendar"] as? String ?? "") { got.insert(key) }
            }
            XCTAssertEqual(got, expected, "query \(c["query"]!)")
        }
    }

    func testQueryParsing() {
        XCTAssertEqual(SearchQuery(#"  Board  "q4 budget"  Réview "#).terms, ["board", "q4 budget", "review"])
        XCTAssertTrue(SearchQuery("   ").isEmpty)
        XCTAssertTrue(SearchQuery(#""""#).isEmpty)
    }

    func testRemindersMatchTitleNotesAndList() {
        let r = ReminderItem(id: "r", title: "Pay rent", due: nil, dueHasTime: false, listID: "l", colorHex: "#000", notes: "landlord")
        XCTAssertTrue(SearchQuery("rent").matches(r))
        XCTAssertTrue(SearchQuery("landlord").matches(r))
        XCTAssertTrue(SearchQuery("home rent").matches(r, listTitle: "Home"))
        XCTAssertFalse(SearchQuery("taxes").matches(r))
    }

    func testResultsUpcomingSoonestFirstThenPastMostRecentFirst() {
        let now = date(2026, 10, 30, 12)
        let events = [
            ev("past-old", date(2026, 1, 5, 9), date(2026, 1, 5, 10)),
            ev("next-week", date(2026, 11, 6, 9), date(2026, 11, 6, 10)),
            ev("past-recent", date(2026, 10, 29, 9), date(2026, 10, 29, 10)),
            ev("now", date(2026, 10, 30, 11), date(2026, 10, 30, 13)),   // in progress counts as upcoming
            ev("tomorrow", date(2026, 10, 31, 9), date(2026, 10, 31, 10)),
        ]
        XCTAssertEqual(SearchWindow.order(events, now: now).map(\.title), ["now", "tomorrow", "next-week", "past-recent", "past-old"])
    }

    func testSearchWindowIsAYearBackTwoAheadAndUnderEventKitsLimit() {
        let r = SearchWindow.range(around: date(2026, 10, 30, 15), calendar: cal)
        XCTAssertEqual(r.start, date(2025, 10, 30))
        XCTAssertEqual(r.end, date(2028, 10, 29))
        XCTAssertLessThan(r.end.timeIntervalSince(r.start), 4 * 365 * 86_400)
    }

    // MARK: list view

    func testAgendaGroupsByDaySkipsEmptyDaysAndRepeatsMultiDayEvents() {
        let events = [
            ev("late", date(2026, 11, 2, 15), date(2026, 11, 2, 16)),
            ev("early", date(2026, 11, 2, 9), date(2026, 11, 2, 10)),
            ev("trip", date(2026, 11, 2), date(2026, 11, 5), allDay: true),        // Nov 2, 3, 4
            ev("overnight", date(2026, 11, 6, 22), date(2026, 11, 7, 2)),          // Nov 6 and 7
        ]
        let days = Agenda.days(events: events, from: date(2026, 11, 1, 8), span: 10, calendar: cal)
        XCTAssertEqual(days.map { cal.component(.day, from: $0.day) }, [2, 3, 4, 6, 7])
        XCTAssertEqual(days[0].events.map(\.title), ["trip", "early", "late"])   // all-day first, then by time
        XCTAssertEqual(days[1].events.map(\.title), ["trip"])
        XCTAssertEqual(days[3].events.map(\.title), ["overnight"])
        XCTAssertEqual(days[4].events.map(\.title), ["overnight"])
    }

    func testAgendaSpanIsClampedAndRemindersLandOnTheirDay() {
        let r = ReminderItem(id: "r", title: "Call", due: date(2026, 11, 3, 10), dueHasTime: true, listID: "l", colorHex: "#000")
        let undated = ReminderItem(id: "u", title: "Someday", due: nil, dueHasTime: false, listID: "l", colorHex: "#000")
        let days = Agenda.days(events: [], reminders: [r, undated], from: date(2026, 11, 1), span: 0, calendar: cal)
        XCTAssertTrue(days.isEmpty)   // span 0 → 1 day (Nov 1), nothing due then
        let week = Agenda.days(events: [], reminders: [r, undated], from: date(2026, 11, 1), span: 7, calendar: cal)
        XCTAssertEqual(week.map(\.reminders.first?.title), ["Call"])
        XCTAssertEqual(Agenda.days(events: [], from: date(2026, 1, 1), span: 9999, calendar: cal).count, 0)
    }

    func testTimeLabels() {
        let overnight = ev("o", date(2026, 11, 6, 22), date(2026, 11, 7, 2))
        XCTAssertEqual(Agenda.timeLabel(overnight, on: date(2026, 11, 7), calendar: cal), "until \(Fmt.time(date(2026, 11, 7, 2)))")
        XCTAssertEqual(Agenda.timeLabel(overnight, on: date(2026, 11, 6), calendar: cal), Fmt.time(date(2026, 11, 6, 22)))
        let long = ev("l", date(2026, 11, 6, 22), date(2026, 11, 9, 2))
        XCTAssertEqual(Agenda.timeLabel(long, on: date(2026, 11, 7), calendar: cal), "All day")
    }

    func testHeadings() {
        let now = date(2026, 10, 30, 12)
        XCTAssertEqual(Agenda.heading(date(2026, 10, 30), now: now, calendar: cal), "Today")
        XCTAssertEqual(Agenda.heading(date(2026, 10, 31), now: now, calendar: cal), "Tomorrow")
        XCTAssertEqual(Agenda.heading(date(2026, 10, 29), now: now, calendar: cal), "Yesterday")
        XCTAssertTrue(Agenda.heading(date(2027, 2, 1), now: now, calendar: cal).contains("2027"))
    }
}
