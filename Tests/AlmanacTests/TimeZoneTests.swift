import XCTest

/// DEVELOPMENT.md §8 (time zone per event).
final class TimeZoneTests: XCTestCase {
    private func fixture() throws -> [String: Any] {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().appendingPathComponent("Sync/fixtures/timezone-cases.json")
        return try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
    }

    private let iso = ISO8601DateFormatter()

    func testSharedKeepWallClockCases() throws {
        let cases = try XCTUnwrap(try fixture()["keepWallClock"] as? [[String: Any]])
        XCTAssertGreaterThanOrEqual(cases.count, 6)
        for c in cases {
            let from = try XCTUnwrap(TimeZone(identifier: c["from"] as! String))
            let to = try XCTUnwrap(TimeZone(identifier: c["to"] as! String))
            let got = EventTimeZone.keepWallClock(try XCTUnwrap(iso.date(from: c["utc"] as! String)), from: from, to: to)
            XCTAssertEqual(iso.string(from: got), c["expect"] as? String, c["note"] as? String ?? "")
        }
    }

    func testSharedNeedsLabelCases() throws {
        let cases = try XCTUnwrap(try fixture()["needsLabel"] as? [[String: Any]])
        for c in cases {
            let got = EventTimeZone.needsLabel(eventZone: c["event"] as? String,
                                               viewer: TimeZone(identifier: c["viewer"] as! String)!,
                                               at: iso.date(from: c["utc"] as! String)!)
            XCTAssertEqual(got, c["expect"] as? Bool, "\(c["event"] ?? "nil") vs \(c["viewer"]!)")
        }
    }

    func testCommonZonesAreValidAndUnique() {
        XCTAssertEqual(Set(EventTimeZone.common.map(\.id)).count, EventTimeZone.common.count)
        for z in EventTimeZone.common { XCTAssertNotNil(TimeZone(identifier: z.id), z.id) }
    }

    func testCityAndOffsetLabels() {
        let d = iso.date(from: "2026-11-10T17:00:00Z")!
        XCTAssertEqual(EventTimeZone.city("America/Los_Angeles"), "Los Angeles")
        XCTAssertEqual(EventTimeZone.city("Asia/Kathmandu"), "Kathmandu")
        XCTAssertEqual(EventTimeZone.city("America/Argentina/Buenos_Aires"), "Buenos Aires")
        XCTAssertEqual(EventTimeZone.offsetLabel(TimeZone(identifier: "America/New_York")!, at: d), "UTC−5")
        XCTAssertEqual(EventTimeZone.offsetLabel(TimeZone(identifier: "Asia/Kolkata")!, at: d), "UTC+5:30")
        XCTAssertEqual(EventTimeZone.offsetLabel(TimeZone(identifier: "UTC")!, at: d), "UTC")
        let range = EventTimeZone.range(start: d, end: d.addingTimeInterval(3600), zone: TimeZone(identifier: "America/Los_Angeles")!)
        XCTAssertTrue(range.hasSuffix("PST"), range)
    }

    // MARK: Bridge dates (DEVELOPMENT.md "Dates and time zones")

    private func mac(_ id: String) -> Calendar {
        var c = Calendar(identifier: .gregorian); c.timeZone = TimeZone(identifier: id)!; return c
    }
    private func tz(_ id: String) -> TimeZone { TimeZone(identifier: id)! }
    private func at(_ s: String) -> Date { iso.date(from: s)! }

    func testDateAloneIsAMacDayWhateverTheEventZone() throws {
        // A Mac in New York (the Studio) and one in Auckland: the day never moves with the event's zone.
        for macZone in ["America/New_York", "Pacific/Auckland", "Asia/Kolkata"] {
            let cal = mac(macZone)
            for zone in [nil, "Asia/Tokyo", "America/Los_Angeles", "Pacific/Honolulu", "Pacific/Kiritimati"] {
                let v = try XCTUnwrap(BridgeDates.parse("2026-11-05", zone: zone.map(tz), calendar: cal))
                XCTAssertFalse(v.hasTime)
                XCTAssertEqual(v.date, cal.startOfDay(for: v.date), "\(macZone) \(zone ?? "nil")")
                XCTAssertEqual(BridgeDates.day(v.date, calendar: cal), "2026-11-05", "\(macZone) \(zone ?? "nil")")
            }
        }
    }

    func testWallClockIsReadInTheGivenZoneAndOffsetsAreExact() {
        let ny = mac("America/New_York")
        XCTAssertEqual(BridgeDates.parse("2026-11-05T09:00:00", zone: tz("Asia/Tokyo"), calendar: ny)?.date, at("2026-11-05T00:00:00Z"))
        XCTAssertEqual(BridgeDates.parse("2026-11-05T09:00", calendar: ny)?.date, at("2026-11-05T14:00:00Z"))
        XCTAssertEqual(BridgeDates.parse("2026-11-05 09:00", zone: tz("America/Los_Angeles"), calendar: ny)?.date, at("2026-11-05T17:00:00Z"))
        // An offset wins over any zone.
        XCTAssertEqual(BridgeDates.parse("2026-11-05T09:00:00-08:00", zone: tz("Asia/Tokyo"), calendar: ny)?.date, at("2026-11-05T17:00:00Z"))
        XCTAssertEqual(BridgeDates.parse("2026-11-05T09:00:00.250Z", calendar: ny)?.hasTime, true)
        for bad in ["", "2026-02-30", "2026-13-01", "2026-11-5", "2026-11-05T24:00", "2026-11-05T09:60", "tomorrow", "2026-11-05T09"] {
            XCTAssertNil(BridgeDates.parse(bad, calendar: ny), bad)
        }
    }

    func testDSTGapMovesForwardAndRepeatedHourTakesTheFirst() {
        let ny = mac("America/New_York")
        // 2026-03-08 02:30 doesn't exist in New York → 03:30 EDT (07:30Z).
        XCTAssertEqual(BridgeDates.parse("2026-03-08T02:30", calendar: ny)?.date, at("2026-03-08T07:30:00Z"))
        // 2026-11-01 01:30 happens twice → the first (EDT, 05:30Z).
        XCTAssertEqual(BridgeDates.parse("2026-11-01T01:30", calendar: ny)?.date, at("2026-11-01T05:30:00Z"))
        // The DST days themselves are still whole days.
        XCTAssertEqual(BridgeDates.parse("2026-03-08", calendar: ny)?.date, at("2026-03-08T05:00:00Z"))
        XCTAssertEqual(BridgeDates.parse("2026-11-01", calendar: ny)?.date, at("2026-11-01T04:00:00Z"))
    }

    func testAllDayDaysAreInclusiveForEventKitAndExclusiveEnds() {
        let ny = mac("America/New_York")
        // EventKit: Nov 5 00:00 – Nov 5 23:59:59 → one day.
        let a = BridgeDates.allDayDays(start: at("2026-11-05T05:00:00Z"), end: at("2026-11-06T04:59:59Z"), calendar: ny)
        XCTAssertEqual(a.first, "2026-11-05"); XCTAssertEqual(a.last, "2026-11-05")
        // Exclusive end at midnight Nov 7 → last day Nov 6.
        let b = BridgeDates.allDayDays(start: at("2026-11-05T05:00:00Z"), end: at("2026-11-07T05:00:00Z"), calendar: ny)
        XCTAssertEqual(b.last, "2026-11-06")
        // A timed event ending at midnight doesn't touch the next day.
        XCTAssertEqual(BridgeDates.lastDayStart(start: at("2026-11-05T03:00:00Z"), end: at("2026-11-06T05:00:00Z"), calendar: ny),
                       at("2026-11-05T05:00:00Z"))
        // Across fall-back (Oct 31 – Nov 1 23:59:59 EST).
        let c = BridgeDates.allDayDays(start: at("2026-10-31T04:00:00Z"), end: at("2026-11-02T04:59:59Z"), calendar: ny)
        XCTAssertEqual(c.first, "2026-10-31"); XCTAssertEqual(c.last, "2026-11-01")
        // Zero-length all-day (start == end) is that day.
        XCTAssertEqual(BridgeDates.allDayDays(start: at("2026-11-05T05:00:00Z"), end: at("2026-11-05T05:00:00Z"), calendar: ny).last, "2026-11-05")
    }

    func testDateAloneEndIncludesThatDay() throws {
        let ny = mac("America/New_York")
        let v = try XCTUnwrap(BridgeDates.parse("2026-03-08", calendar: ny))
        XCTAssertEqual(BridgeDates.inclusiveEnd(v, calendar: ny), at("2026-03-09T04:00:00Z"))   // 23-hour day
        let t = try XCTUnwrap(BridgeDates.parse("2026-03-08T12:00", calendar: ny))
        XCTAssertEqual(BridgeDates.inclusiveEnd(t, calendar: ny), t.date)
    }

    func testCreateAllDayFromADateInAnotherZoneKeepsTheDay() throws {
        // Old code read "2026-11-05" at Tokyo midnight, then took the New York day: Nov 4.
        let ny = mac("America/New_York")
        let t = try BridgeDates.resolve(["start": "2026-11-05", "timeZone": "Asia/Tokyo"], existing: nil, calendar: ny)
        XCTAssertTrue(t.allDay)
        XCTAssertNil(t.zoneID)
        XCTAssertEqual(BridgeDates.day(t.start, calendar: ny), "2026-11-05")
        XCTAssertEqual(t.end, at("2026-11-06T04:59:59Z"))   // EventKit's form: 23:59:59 on the last day
        let multi = try BridgeDates.resolve(["start": "2026-11-05", "end": "2026-11-07", "allDay": true, "timeZone": "Pacific/Auckland"],
                                            existing: nil, calendar: ny)
        XCTAssertEqual(BridgeDates.allDayDays(start: multi.start, end: multi.end, calendar: ny).last, "2026-11-07")
        let byLength = try BridgeDates.resolve(["start": "2026-11-05", "durationMinutes": 2880], existing: nil, calendar: ny)
        XCTAssertEqual(BridgeDates.day(byLength.end, calendar: ny), "2026-11-06")
        XCTAssertThrowsError(try BridgeDates.resolve(["start": "2026-11-05", "end": "2026-11-04"], existing: nil, calendar: ny))
    }

    func testNewTimedEventsGetAnExplicitZone() throws {
        let ny = mac("America/New_York")
        let here = try BridgeDates.resolve(["start": "2026-11-05T09:00"], existing: nil, calendar: ny)
        XCTAssertEqual(here.zoneID, "America/New_York")
        XCTAssertEqual(here.start, at("2026-11-05T14:00:00Z"))
        XCTAssertEqual(here.end, at("2026-11-05T15:00:00Z"))
        let tokyo = try BridgeDates.resolve(["start": "2026-11-05T09:00:00", "end": "2026-11-05T09:45:00", "timeZone": "Asia/Tokyo"],
                                            existing: nil, calendar: ny)
        XCTAssertEqual(tokyo.zoneID, "Asia/Tokyo")
        XCTAssertEqual(tokyo.start, at("2026-11-05T00:00:00Z"))
        XCTAssertEqual(tokyo.end, at("2026-11-05T00:45:00Z"))
        // A client in Los Angeles sends its offset and its zone: exact instant, LA zone.
        let la = try BridgeDates.resolve(["start": "2026-11-05T09:00:00-08:00", "timeZone": "America/Los_Angeles", "allDay": false],
                                         existing: nil, calendar: ny)
        XCTAssertEqual(la.zoneID, "America/Los_Angeles"); XCTAssertEqual(la.start, at("2026-11-05T17:00:00Z"))
        let floating = try BridgeDates.resolve(["start": "2026-11-05T09:00:00", "timeZone": NSNull()], existing: nil, calendar: ny)
        XCTAssertNil(floating.zoneID); XCTAssertFalse(floating.allDay); XCTAssertEqual(floating.start, at("2026-11-05T14:00:00Z"))
    }

    func testDateAloneOnATimedEventIsRefused() {
        let ny = mac("America/New_York")
        let timed = BridgeDates.Existing(start: at("2026-11-05T14:00:00Z"), end: at("2026-11-05T15:00:00Z"), allDay: false, zone: tz("America/New_York"))
        let cases: [([String: Any], BridgeDates.Existing?)] = [
            (["start": "2026-11-06"], timed),
            (["end": "2026-11-06"], timed),
            (["start": "2026-11-06", "allDay": false], nil),
            (["start": "2026-11-06T09:00", "end": "2026-11-06"], nil),
        ]
        for (f, x) in cases {
            XCTAssertThrowsError(try BridgeDates.resolve(f, existing: x, calendar: ny), "\(f)") { e in
                XCTAssertTrue((e as? BridgeDates.Problem)?.message.contains("date alone means all day") == true)
            }
        }
        for f: [String: Any] in [["start": "soon"], ["start": ""], ["end": "2026-02-30T10:00"], ["timeZone": "Mars/Base"]] {
            XCTAssertThrowsError(try BridgeDates.resolve(f, existing: timed, calendar: ny), "\(f)")
        }
        XCTAssertThrowsError(try BridgeDates.resolve(["title": "x"], existing: nil, calendar: ny))
        XCTAssertThrowsError(try BridgeDates.resolve(["start": "2026-11-05T10:00", "end": "2026-11-05T09:00"], existing: nil, calendar: ny))
    }

    func testUpdateWallClockIsReadInTheEventsOwnZone() throws {
        let ny = mac("America/New_York")
        let tokyoEvent = BridgeDates.Existing(start: at("2026-11-05T00:00:00Z"), end: at("2026-11-05T00:45:00Z"), allDay: false, zone: tz("Asia/Tokyo"))
        let moved = try BridgeDates.resolve(["start": "2026-11-05T10:00"], existing: tokyoEvent, calendar: ny)
        XCTAssertEqual(moved.start, at("2026-11-05T01:00:00Z"))         // 10:00 Tokyo
        XCTAssertEqual(moved.end, at("2026-11-05T01:45:00Z"))           // length kept
        XCTAssertEqual(moved.zoneID, "Asia/Tokyo")
        let floatingEvent = BridgeDates.Existing(start: at("2026-11-05T14:00:00Z"), end: at("2026-11-05T15:00:00Z"), allDay: false, zone: nil)
        let f = try BridgeDates.resolve(["start": "2026-11-05T11:00"], existing: floatingEvent, calendar: ny)
        XCTAssertEqual(f.start, at("2026-11-05T16:00:00Z")); XCTAssertNil(f.zoneID)   // Mac clock, still floating
        // Only the zone: instants stay.
        let z = try BridgeDates.resolve(["timeZone": "Europe/London"], existing: tokyoEvent, calendar: ny)
        XCTAssertEqual(z.start, tokyoEvent.start); XCTAssertEqual(z.zoneID, "Europe/London")
        // Untouched update keeps EventKit's own end (23:59:59), not a recomputed one.
        let allDay = BridgeDates.Existing(start: at("2026-11-05T05:00:00Z"), end: at("2026-11-06T04:59:59Z"), allDay: true, zone: nil)
        XCTAssertEqual(try BridgeDates.resolve(["title": "x"], existing: allDay, calendar: ny),
                       BridgeDates.Times(start: allDay.start, end: allDay.end, allDay: true, zoneID: nil))
    }

    func testMovingAnAllDayEventAcrossDSTKeepsItsDays() throws {
        let ny = mac("America/New_York")
        // Mar 6 – Mar 7 (two days, EventKit end Mar 7 23:59:59 EST), moved to Mar 8 (spring-forward day).
        let x = BridgeDates.Existing(start: at("2026-03-06T05:00:00Z"), end: at("2026-03-08T04:59:59Z"), allDay: true, zone: nil)
        let t = try BridgeDates.resolve(["start": "2026-03-08"], existing: x, calendar: ny)
        XCTAssertEqual(BridgeDates.allDayDays(start: t.start, end: t.end, calendar: ny).first, "2026-03-08")
        XCTAssertEqual(BridgeDates.allDayDays(start: t.start, end: t.end, calendar: ny).last, "2026-03-09")
        // Back across fall-back: Nov 1 – Nov 2 moved to Oct 31.
        let y = BridgeDates.Existing(start: at("2026-11-01T04:00:00Z"), end: at("2026-11-03T04:59:59Z"), allDay: true, zone: nil)
        let u = try BridgeDates.resolve(["start": "2026-10-31T00:00:00-04:00"], existing: y, calendar: ny)
        XCTAssertEqual(BridgeDates.allDayDays(start: u.start, end: u.end, calendar: ny).last, "2026-11-01")
        // Timed → all-day keeps the days the event touched; all-day → timed defaults to an hour in this Mac's zone.
        let night = BridgeDates.Existing(start: at("2026-11-05T03:00:00Z"), end: at("2026-11-06T05:00:00Z"), allDay: false, zone: tz("America/New_York"))
        let n = try BridgeDates.resolve(["allDay": true], existing: night, calendar: ny)
        XCTAssertEqual(BridgeDates.allDayDays(start: n.start, end: n.end, calendar: ny).first, "2026-11-04")
        XCTAssertEqual(BridgeDates.allDayDays(start: n.start, end: n.end, calendar: ny).last, "2026-11-05")   // ends at midnight
        let timed = try BridgeDates.resolve(["allDay": false, "start": "2026-11-05T09:00"], existing: allDayNov5, calendar: ny)
        XCTAssertEqual(timed.zoneID, "America/New_York"); XCTAssertEqual(timed.end.timeIntervalSince(timed.start), 3600)
    }

    private var allDayNov5: BridgeDates.Existing {
        BridgeDates.Existing(start: at("2026-11-05T05:00:00Z"), end: at("2026-11-06T04:59:59Z"), allDay: true, zone: nil)
    }

    func testTimedMoveKeepsRealLengthAcrossDST() throws {
        let ny = mac("America/New_York")
        // 01:00–03:00 EDT on Oct 31, moved to 01:00 on Nov 1 (fall-back): still two hours long.
        let x = BridgeDates.Existing(start: at("2026-10-31T05:00:00Z"), end: at("2026-10-31T07:00:00Z"), allDay: false, zone: tz("America/New_York"))
        let t = try BridgeDates.resolve(["start": "2026-11-01T01:00"], existing: x, calendar: ny)
        XCTAssertEqual(t.start, at("2026-11-01T05:00:00Z"))
        XCTAssertEqual(t.end.timeIntervalSince(t.start), 7200)
    }
}
