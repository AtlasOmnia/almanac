import XCTest

/// DEVELOPMENT.md §9 (event templates).
final class TemplateTests: XCTestCase {
    private let iso = ISO8601DateFormatter()

    private func fixture() throws -> [String: Any] {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().appendingPathComponent("Sync/fixtures/template-cases.json")
        return try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
    }

    func testSharedPayloadCasesAreSanitized() throws {
        let cases = try XCTUnwrap(try fixture()["payloads"] as? [[String: Any]])
        for c in cases {
            let data = try JSONSerialization.data(withJSONObject: c["record"]!)
            let p = try JSONDecoder().decode(EventTemplate.Payload.self, from: data)
            let t = EventTemplate(id: UUID(), payload: p)
            let e = try XCTUnwrap(c["expect"] as? [String: Any])
            let note = c["note"] as? String ?? ""
            XCTAssertEqual(t.name, e["name"] as? String, note)
            XCTAssertEqual(t.durationMinutes, e["durationMinutes"] as? Int, note)
            XCTAssertEqual(t.startTime, e["startTime"] as? String, note)
            XCTAssertEqual(t.alertMinutes, e["alertMinutes"] as? Int, note)
            XCTAssertEqual(t.timeZoneID, e["timeZoneID"] as? String, note)
        }
    }

    func testSharedTimesCases() throws {
        let f = try fixture()
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = TimeZone(identifier: f["zone"] as! String)!
        let now = try XCTUnwrap(iso.date(from: f["now"] as! String))
        let cases = try XCTUnwrap(f["times"] as? [[String: Any]])
        XCTAssertGreaterThanOrEqual(cases.count, 7)
        for c in cases {
            let spec = try XCTUnwrap(c["template"] as? [String: Any])
            let t = EventTemplate(name: "T", title: "T", durationMinutes: spec["durationMinutes"] as! Int,
                                  allDay: spec["allDay"] as? Bool ?? false, startTime: spec["startTime"] as? String,
                                  timeZoneID: spec["timeZoneID"] as? String)
            let r = t.times(anchor: iso.date(from: c["anchor"] as! String)!, anchorHasTime: c["anchorHasTime"] as! Bool,
                            now: now, calendar: cal)
            XCTAssertEqual(iso.string(from: r.start), c["start"] as? String, c["note"] as? String ?? "")
            XCTAssertEqual(iso.string(from: r.end), c["end"] as? String, c["note"] as? String ?? "")
        }
    }

    func testPayloadRoundTripKeepsEverything() throws {
        let t = EventTemplate(name: "1:1", title: "1:1 with Sam", durationMinutes: 30, location: "Room 4B", notes: "agenda",
                              url: "https://example.com", calendarKey: "iCloud/Work", alertMinutes: 10, startTime: "11:30",
                              timeZoneID: "America/Chicago")
        let data = try JSONEncoder().encode(t.payload)
        let back = EventTemplate(id: t.id, payload: try JSONDecoder().decode(EventTemplate.Payload.self, from: data))
        XCTAssertEqual(back, t)
    }

    func testFromEventKeepsTimeLengthAndZone() {
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = TimeZone(identifier: "America/New_York")!
        let s = iso.date(from: "2026-11-05T00:00:00Z")!   // 9:00 Tokyo
        var e = CalEvent(itemID: "x", externalID: nil, title: "Tokyo sync", start: s, end: s.addingTimeInterval(45 * 60),
                         location: "Zoom", calendarID: "c", alarmMinutes: [15])
        e.timeZoneID = "Asia/Tokyo"
        let t = EventTemplate.from(e, calendarKey: "iCloud/Work", calendar: cal)
        XCTAssertEqual(t.startTime, "09:00")
        XCTAssertEqual(t.durationMinutes, 45)
        XCTAssertEqual(t.timeZoneID, "Asia/Tokyo")
        XCTAssertEqual(t.alertMinutes, 15)
        XCTAssertEqual(t.calendarKey, "iCloud/Work")
        let allDay = CalEvent(itemID: "y", externalID: nil, title: "Trip", start: iso.date(from: "2026-11-04T05:00:00Z")!,
                              end: iso.date(from: "2026-11-07T05:00:00Z")!, isAllDay: true, calendarID: "c")
        let at = EventTemplate.from(allDay, calendarKey: nil, calendar: cal)
        XCTAssertEqual(at.durationMinutes, 3 * 1440)
        XCTAssertNil(at.startTime)
        XCTAssertTrue(at.allDay)
    }

    func testParseTime() {
        XCTAssertEqual(EventTemplate.parseTime("07:05")?.hour, 7)
        XCTAssertNil(EventTemplate.parseTime("7:5"))
        XCTAssertNil(EventTemplate.parseTime("24:00"))
        XCTAssertNil(EventTemplate.parseTime("12:60"))
        XCTAssertNil(EventTemplate.parseTime("noon"))
    }
}
