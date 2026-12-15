import XCTest

/// Hermes bridge `travel` op (DEVELOPMENT.md): request parsing, origin selection, depart-by math,
/// null/reason cases and the bounded Apple Maps wait. The ETA provider is injected; nothing touches the network.
final class TravelBridgeTests: XCTestCase {
    private let home = "123 Private Street, Example City"
    private let t0 = Date(timeIntervalSinceReferenceDate: 800_000_000)   // arbitrary fixed instant

    private func ev(_ id: String, _ title: String, at minutes: Double, length: Double = 60, location: String?,
                    allDay: Bool = false) -> CalEvent {
        let s = t0.addingTimeInterval(minutes * 60)
        return CalEvent(itemID: id, externalID: nil, title: title, start: s, end: s.addingTimeInterval(length * 60),
                        isAllDay: allDay, location: location, calendarID: "c")
    }

    private let auto = TravelSetting(mode: .automatic, transport: .driving)

    // MARK: request parsing

    func testParseSingleFromEventObject() throws {
        let r = try TravelBridge.Request.parse(["op": "travel", "event": ["id": "E1", "occurrence": "2026-11-28T09:00:00-05:00"]])
        guard case let .single(ref) = r.target else { return XCTFail("expected single") }
        XCTAssertEqual(ref["id"] as? String, "E1")
        XCTAssertEqual(ref["occurrence"] as? String, "2026-11-28T09:00:00-05:00")
        XCTAssertNil(r.transport)
        XCTAssertEqual(r.timeout, TravelBridge.defaultTimeout)
    }

    func testParseSingleFromTopLevelIdAndOccurrence() throws {
        let r = try TravelBridge.Request.parse(["op": "travel", "id": "E1", "occurrence": "2026-11-28T09:00:00-05:00", "transport": "Walking"])
        guard case let .single(ref) = r.target else { return XCTFail("expected single") }
        XCTAssertEqual(ref["id"] as? String, "E1")
        XCTAssertEqual(ref["occurrence"] as? String, "2026-11-28T09:00:00-05:00")
        XCTAssertEqual(r.transport, .walking)
    }

    func testParseWindowAndLimitClamp() throws {
        let r = try TravelBridge.Request.parse(["op": "travel", "start": "2026-11-28", "end": "2026-11-29", "limit": 500])
        guard case .window = r.target else { return XCTFail("expected window") }
        XCTAssertEqual(r.limit, TravelBridge.batchLimit)
        XCTAssertEqual(try TravelBridge.Request.parse(["start": "2026-11-28", "limit": 0]).limit, 1)
    }

    func testParseRejectsUnknownTransportAndMissingTarget() {
        XCTAssertThrowsError(try TravelBridge.Request.parse(["id": "E1", "transport": "helicopter"]))
        XCTAssertThrowsError(try TravelBridge.Request.parse(["op": "travel"]))
    }

    func testParseTimeoutIsClamped() throws {
        XCTAssertEqual(try TravelBridge.Request.parse(["id": "E1", "timeoutSeconds": 120]).timeout, TravelBridge.defaultTimeout)
        XCTAssertEqual(try TravelBridge.Request.parse(["id": "E1", "timeoutSeconds": 0.01]).timeout, 1)
    }

    // MARK: origin selection

    func testOriginIsPreviousEventWithItsTitleAsLabel() {
        let lunch = ev("L", "Lunch with Pat", at: 0, location: "Sample Bistro, Exampleton")
        let meet = ev("M", "Site visit", at: 90, location: "Exampleton General Hospital")
        let p = TravelBridge.plan(for: meet, setting: auto, dayEvents: [lunch, meet], home: home, transport: nil)
        XCTAssertEqual(p, .automatic(origin: "Sample Bistro, Exampleton", destination: "Exampleton General Hospital",
                                     transport: .driving, kind: .previousEvent, label: "Lunch with Pat"))
    }

    func testOriginFallsBackToHomeLabelledHome() {
        let meet = ev("M", "Site visit", at: 90, location: "Exampleton General Hospital")
        let p = TravelBridge.plan(for: meet, setting: auto, dayEvents: [meet], home: home, transport: .transit)
        XCTAssertEqual(p, .automatic(origin: home, destination: "Exampleton General Hospital", transport: .transit, kind: .home, label: "home"))
    }

    func testPreviousEventTooEarlyUsesHome() {
        let breakfast = ev("B", "Breakfast", at: -300, location: "Cafe")   // ended > 3 h before
        let meet = ev("M", "Site visit", at: 90, location: "Exampleton General Hospital")
        guard case let .automatic(_, _, _, kind, _) = TravelBridge.plan(for: meet, setting: auto, dayEvents: [breakfast, meet], home: home, transport: nil)
        else { return XCTFail("expected automatic") }
        XCTAssertEqual(kind, .home)
    }

    func testSameLocationAsPreviousEventIsAlreadyThere() {
        let a = ev("A", "Morning block", at: 0, location: "Exampleton General Hospital")
        let b = ev("B", "Afternoon block", at: 90, location: "exampleton general hospital")
        XCTAssertEqual(TravelBridge.plan(for: b, setting: auto, dayEvents: [a, b], home: home, transport: nil), .unavailable(reason: "already_there"))
    }

    func testNoHomeAndNoPreviousEventIsNoOrigin() {
        let meet = ev("M", "Site visit", at: 90, location: "Exampleton General Hospital")
        XCTAssertEqual(TravelBridge.plan(for: meet, setting: auto, dayEvents: [meet], home: "", transport: nil), .unavailable(reason: "no_origin"))
    }

    // MARK: null / reason cases

    func testReasonsForLocationAndMode() {
        let none = TravelSetting()
        XCTAssertEqual(TravelBridge.plan(for: ev("1", "x", at: 0, location: nil), setting: auto, dayEvents: [], home: home, transport: nil),
                       .unavailable(reason: "no_location"))
        XCTAssertEqual(TravelBridge.plan(for: ev("2", "x", at: 0, location: "https://zoom.us/j/1"), setting: auto, dayEvents: [], home: home, transport: nil),
                       .unavailable(reason: "virtual_location"))
        XCTAssertEqual(TravelBridge.plan(for: ev("3", "x", at: 0, location: "Office", allDay: true), setting: auto, dayEvents: [], home: home, transport: nil),
                       .unavailable(reason: "all_day"))
        XCTAssertEqual(TravelBridge.plan(for: ev("4", "x", at: 0, location: "Office"), setting: none, dayEvents: [], home: home, transport: nil),
                       .unavailable(reason: "travel_mode_none"))
        XCTAssertEqual(TravelBridge.plan(for: ev("5", "x", at: 0, location: nil), setting: none, dayEvents: [], home: home, transport: nil),
                       .unavailable(reason: "no_location"))
    }

    func testFixedModeNeedsNoOriginAndIgnoresTransportOverride() {
        let fixed = TravelSetting(mode: .fixed, fixedMinutes: 20, transport: .walking)
        XCTAssertEqual(TravelBridge.plan(for: ev("1", "x", at: 0, location: "Office"), setting: fixed, dayEvents: [], home: "", transport: .driving),
                       .fixed(minutes: 20, transport: .walking))
    }

    // MARK: depart-by math and JSON

    func testAutomaticEstimateDepartByAndJSON() async {
        let meet = ev("M", "Site visit", at: 90, location: "Exampleton General Hospital")
        let plan = TravelBridge.plan(for: meet, setting: auto, dayEvents: [meet], home: home, transport: nil)
        final class Asked: @unchecked Sendable { var v: (String, String, Transport, Date)? }
        let box = Asked()
        let out = await TravelBridge.resolve(plan, start: meet.start, cached: nil, timeout: 5) { o, d, t, arrival in
            box.v = (o, d, t, arrival); return 27
        }
        let asked = box.v
        XCTAssertEqual(asked?.0, home); XCTAssertEqual(asked?.1, "Exampleton General Hospital")
        XCTAssertEqual(asked?.2, .driving); XCTAssertEqual(asked?.3, meet.start)
        guard case let .estimate(e) = out else { return XCTFail("expected estimate, got \(out)") }
        XCTAssertEqual(e.minutes, 27)
        XCTAssertEqual(e.departBy, meet.start.addingTimeInterval(-27 * 60))
        XCTAssertEqual(e.departBy, TravelPlanner.leaveBy(meet, minutes: 27))
        XCTAssertEqual(e.source, .appleMaps); XCTAssertFalse(e.cached)

        let j = TravelBridge.json(out) { "T\($0.timeIntervalSinceReferenceDate)" }
        let t = j["travel"] as? [String: Any]
        XCTAssertEqual(t?["minutes"] as? Int, 27)
        XCTAssertEqual(t?["transport"] as? String, "driving")
        XCTAssertEqual(t?["origin_kind"] as? String, "home")
        XCTAssertEqual(t?["origin_label"] as? String, "home")
        XCTAssertEqual(t?["source"] as? String, "apple_maps")
        XCTAssertEqual(t?["cached"] as? Bool, false)
        XCTAssertEqual(t?["depart_by"] as? String, "T\(meet.start.timeIntervalSinceReferenceDate - 1620)")
        XCTAssertNil(j["reason"])
    }

    func testJSONNeverContainsHomeAddress() async throws {
        let meet = ev("M", "Site visit", at: 90, location: "Exampleton General Hospital")
        let plan = TravelBridge.plan(for: meet, setting: auto, dayEvents: [meet], home: home, transport: nil)
        let out = await TravelBridge.resolve(plan, start: meet.start, cached: nil, timeout: 5) { _, _, _, _ in 12 }
        let data = try JSONSerialization.data(withJSONObject: TravelBridge.json(out) { _ in "x" })
        XCTAssertFalse(String(decoding: data, as: UTF8.self).contains("Private Street"))
    }

    func testCachedMinutesSkipProvider() async {
        let meet = ev("M", "Site visit", at: 90, location: "Exampleton General Hospital")
        let plan = TravelBridge.plan(for: meet, setting: auto, dayEvents: [meet], home: home, transport: nil)
        let out = await TravelBridge.resolve(plan, start: meet.start, cached: 9, timeout: 5) { _, _, _, _ in
            XCTFail("provider must not be called when cached"); return 0
        }
        guard case let .estimate(e) = out else { return XCTFail("expected estimate") }
        XCTAssertEqual(e.minutes, 9); XCTAssertTrue(e.cached)
    }

    func testFixedEstimateJSON() async {
        let e1 = ev("1", "x", at: 0, location: "Office")
        let out = await TravelBridge.resolve(.fixed(minutes: 20, transport: .walking), start: e1.start, cached: nil, timeout: 5) { _, _, _, _ in
            XCTFail("fixed mode never asks Apple Maps"); return 0
        }
        let t = TravelBridge.json(out) { _ in "d" }["travel"] as? [String: Any]
        XCTAssertEqual(t?["minutes"] as? Int, 20)
        XCTAssertEqual(t?["origin_kind"] as? String, "fixed")
        XCTAssertEqual(t?["source"] as? String, "fixed")
        XCTAssertTrue(t?["origin_label"] is NSNull)
    }

    func testUnavailableJSONHasNullTravelAndReason() async {
        let out = await TravelBridge.resolve(.unavailable(reason: "no_location"), start: t0, cached: nil, timeout: 5) { _, _, _, _ in 1 }
        let j = TravelBridge.json(out) { _ in "d" }
        XCTAssertTrue(j["travel"] is NSNull)
        XCTAssertEqual(j["reason"] as? String, "no_location")
        XCTAssertNil(j["detail"])
    }

    // MARK: Apple Maps errors and the bounded wait

    func testProviderErrorIsEtaError() async {
        let plan = TravelBridge.Plan.automatic(origin: "a", destination: "b", transport: .driving, kind: .home, label: "home")
        let out = await TravelBridge.resolve(plan, start: t0, cached: nil, timeout: 5) { _, _, _, _ in
            throw NSError(domain: "MK", code: 4, userInfo: [NSLocalizedDescriptionKey: "No map result for “b”"])
        }
        XCTAssertEqual(out, .unavailable(reason: "eta_error", detail: "Travel estimate unavailable."))
    }

    func testSlowProviderTimesOutInsteadOfBlocking() async {
        let plan = TravelBridge.Plan.automatic(origin: "a", destination: "b", transport: .driving, kind: .home, label: "home")
        let began = Date()
        let out = await TravelBridge.resolve(plan, start: t0, cached: nil, timeout: 0.2) { _, _, _, _ in
            // Ignores cancellation, like a MapKit request that never calls back.
            await withCheckedContinuation { (c: CheckedContinuation<Void, Never>) in
                DispatchQueue.global().asyncAfter(deadline: .now() + 3) { c.resume() }
            }
            return 5
        }
        XCTAssertLessThan(Date().timeIntervalSince(began), 1.5)
        guard case let .unavailable(reason, detail) = out else { return XCTFail("expected eta_error") }
        XCTAssertEqual(reason, "eta_error")
        XCTAssertTrue(detail?.contains("didn't answer") ?? false, detail ?? "")
    }

    func testBatchStopsAtTimeBudget() async {
        var clock = t0
        let outs = await TravelBridge.batch(Array(1...4), budget: 10, now: { clock }) { item, remaining in
            XCTAssertLessThanOrEqual(remaining, TravelBridge.defaultTimeout)
            clock = clock.addingTimeInterval(6)   // each item takes 6 s
            return .unavailable(reason: "ok\(item)", detail: nil)
        }
        XCTAssertEqual(outs.count, 4)
        XCTAssertEqual(outs[0], .unavailable(reason: "ok1", detail: nil))
        XCTAssertEqual(outs[1], .unavailable(reason: "ok2", detail: nil))
        guard case let .unavailable(r, d) = outs[2] else { return XCTFail() }
        XCTAssertEqual(r, "eta_error"); XCTAssertTrue(d?.contains("time budget") ?? false)
        XCTAssertEqual(outs[3], outs[2])
    }
}
