import XCTest

/// DEVELOPMENT.md §3 (group scheduling, free/busy).
final class SchedulingTests: XCTestCase {
    private var cal: Calendar = {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = TimeZone(identifier: "America/New_York")!
        return c
    }()

    private func fixture() throws -> [String: Any] {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().appendingPathComponent("Sync/fixtures/scheduling-cases.json")
        return try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
    }

    private func at(_ day: String, _ hm: String) -> Date {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.timeZone = cal.timeZone
        f.dateFormat = "yyyy-MM-dd HH:mm"
        return f.date(from: "\(day) \(hm)")!
    }

    private func hm(_ d: Date) -> String {
        let c = cal.dateComponents([.hour, .minute], from: d)
        return String(format: "%02d:%02d", c.hour!, c.minute!)
    }

    func testSharedCandidateCases() throws {
        let f = try fixture()
        let day = f["day"] as! String
        let now = ISO8601DateFormatter().date(from: f["now"] as! String)!
        for c in try XCTUnwrap(f["candidates"] as? [[String: Any]]) {
            let people = (c["people"] as! [[String: Any]]).map { p in
                PersonBusy(who: p["who"] as! String, busy: (p["busy"] as! [[String]]).map { DateInterval(start: at(day, $0[0]), end: at(day, $0[1])) })
            }
            let got = GroupScheduling.candidates(people: people, days: [at(day, "00:00")], startHour: 9, endHour: 17,
                                                 durationMinutes: c["durationMinutes"] as! Int, now: now, calendar: cal)
            let note = c["note"] as! String
            if let expect = c["expect"] as? [String] {
                XCTAssertEqual(got.map { hm($0.start) }, expect, note)
            } else {
                XCTAssertEqual(got.count, c["expectCount"] as? Int, note)
                XCTAssertEqual(got.first.map { hm($0.start) }, c["expectFirst"] as? String, note)
                XCTAssertEqual(got.last.map { hm($0.start) }, c["expectLast"] as? String, note)
            }
            XCTAssertTrue(got.allSatisfy { $0.duration == TimeInterval((c["durationMinutes"] as! Int) * 60) }, note)
        }
    }

    func testSharedSuggestCases() throws {
        for c in try XCTUnwrap(try fixture()["suggest"] as? [[String: Any]]) {
            let slots = (c["slots"] as! [String]).map { s -> DateInterval in
                let p = s.split(separator: " ")
                return DateInterval(start: at(String(p[0]), String(p[1])), duration: 1800)
            }
            let got = GroupScheduling.suggest(slots, limit: c["limit"] as! Int, calendar: cal)
            let expect = (c["expect"] as! [String]).map { s -> Date in
                let p = s.split(separator: " ")
                return at(String(p[0]), String(p[1]))
            }
            XCTAssertEqual(got.map(\.start), expect, c["note"] as! String)
        }
    }

    func testMergeAndHoldNotes() {
        let a = at("2026-11-03", "09:00"), b = at("2026-11-03", "10:00"), c = at("2026-11-03", "11:00")
        XCTAssertEqual(GroupScheduling.merge([DateInterval(start: b, end: c), DateInterval(start: a, end: b)]),
                       [DateInterval(start: a, end: c)])
        let p = Proposal(title: "Design review", durationMinutes: 30)
        XCTAssertEqual(Proposal.id(inNotes: Proposal.holdNotes(p, count: 3)), p.id)
        XCTAssertNil(Proposal.id(inNotes: "nothing here"))
        XCTAssertEqual(Proposal.holdTitle(""), "Hold: Meeting")
    }

    func testProposalText() {
        let t = [DateInterval(start: at("2026-11-03", "09:00"), duration: 1800)]
        let text = GroupScheduling.proposalText(title: "Sync", times: t, zone: cal.timeZone)
        XCTAssertTrue(text.hasPrefix("Proposed times for Sync (EST):"), text)
        XCTAssertTrue(text.contains("Tue"), text)
    }
}
