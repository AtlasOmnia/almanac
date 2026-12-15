import XCTest

/// DEVELOPMENT.md §10 (printing) and §5 (nothing platform-specific to test for Siri here).
final class PrintTests: XCTestCase {
    private var cal: Calendar = {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = TimeZone(identifier: "America/New_York")!
        c.firstWeekday = 1
        return c
    }()

    private func date(_ y: Int, _ m: Int, _ d: Int, _ h: Int = 0) -> Date {
        cal.date(from: DateComponents(year: y, month: m, day: d, hour: h))!
    }

    private func ev(_ t: String, _ day: Int, _ h: Int, loc: String? = nil) -> CalEvent {
        CalEvent(itemID: t, externalID: nil, title: t, start: date(2026, 11, day, h), end: date(2026, 11, day, h + 1),
                 location: loc, calendarID: "c")
    }

    func testPlanPerMode() {
        let sel = date(2026, 11, 4, 10)
        let week = (1...7).map { date(2026, 11, $0) }
        let w = PrintPlan.make(mode: .week, selected: sel, visibleDays: week, listSpan: 30, calendar: cal)
        XCTAssertEqual(w.layout, .agenda)
        XCTAssertEqual(w.start, date(2026, 11, 1))
        XCTAssertEqual(w.end, date(2026, 11, 8))
        let m = PrintPlan.make(mode: .month, selected: sel, visibleDays: [], listSpan: 30, calendar: cal)
        XCTAssertEqual(m.layout, .month)
        XCTAssertEqual(m.start, date(2026, 11, 1))
        XCTAssertEqual(m.end, date(2026, 12, 1))
        XCTAssertEqual(m.title, "November 2026")
        XCTAssertEqual(PrintPlan.make(mode: .year, selected: sel, visibleDays: [], listSpan: 30, calendar: cal).layout, .month)
        let l = PrintPlan.make(mode: .list, selected: sel, visibleDays: [], listSpan: 10, calendar: cal)
        XCTAssertEqual(l.start, date(2026, 11, 4))
        XCTAssertEqual(l.end, date(2026, 11, 14))
        let d = PrintPlan.make(mode: .day, selected: sel, visibleDays: [date(2026, 11, 4)], listSpan: 30, calendar: cal)
        XCTAssertEqual(d.end, date(2026, 11, 5))
        XCTAssertTrue(d.title.contains("Wednesday"), d.title)
    }

    func testShortRangeIsOnePage() {
        let days = Agenda.days(events: [ev("a", 2, 9), ev("b", 3, 10, loc: "HQ")], from: date(2026, 11, 1), span: 7, calendar: cal)
        let pages = PrintPagination.pages(days)
        XCTAssertEqual(pages.count, 1)
        XCTAssertEqual(pages[0].blocks.map(\.events.count), [1, 1])
        XCTAssertEqual(PrintPagination.pages([]).count, 1)   // empty range still prints a page
    }

    func testLongDaySplitsWithContinuedHeaderAndKeepsEveryEvent() {
        let busy = (0..<60).map { i in
            CalEvent(itemID: "e\(i)", externalID: nil, title: "e\(i)", start: date(2026, 11, 2, 6).addingTimeInterval(Double(i) * 600),
                     end: date(2026, 11, 2, 6).addingTimeInterval(Double(i) * 600 + 600), calendarID: "c")
        }
        let days = Agenda.days(events: busy + [ev("next", 3, 9)], from: date(2026, 11, 2), span: 2, calendar: cal)
        let pages = PrintPagination.pages(days, linesPerPage: 46)
        XCTAssertEqual(pages.count, 2)
        XCTAssertFalse(pages[0].blocks[0].continued)
        XCTAssertTrue(pages[1].blocks[0].continued)
        XCTAssertEqual(pages.flatMap { $0.blocks.flatMap(\.events) }.count, 61)
        for p in pages {   // never over the page budget
            let used = p.blocks.reduce(0) { $0 + 2 + $1.events.reduce(0) { $0 + (($1.location ?? "").isEmpty ? 1 : 2) } + $1.reminders.count }
            XCTAssertLessThanOrEqual(used, 46)
        }
    }

    func testDayDoesNotStartAtTheVeryBottom() {
        // 42 lines used by a 40-event day (2 + 40) → next day (header + event = 3 lines) still fits within 46 → same page;
        // 44 used → next day moves to a new page
        func day(_ n: Int, _ d: Int) -> [CalEvent] {
            (0..<n).map { i in CalEvent(itemID: "\(d)-\(i)", externalID: nil, title: "x", start: date(2026, 11, d, 6).addingTimeInterval(Double(i) * 60),
                                         end: date(2026, 11, d, 6).addingTimeInterval(Double(i) * 60 + 60), calendarID: "c") }
        }
        let a = PrintPagination.pages(Agenda.days(events: day(40, 2) + day(1, 3), from: date(2026, 11, 2), span: 2, calendar: cal))
        XCTAssertEqual(a.count, 1)
        let b = PrintPagination.pages(Agenda.days(events: day(42, 2) + day(1, 3), from: date(2026, 11, 2), span: 2, calendar: cal))
        XCTAssertEqual(b.count, 2)
        XCTAssertFalse(b[1].blocks[0].continued)
    }
}
