import AlmanacSyncKit
import Foundation
import XCTest

/// Shared event state for the concurrency tests: what EventKit would hold, touched from two threads.
final class FakeEvent: @unchecked Sendable {
    private let lock = NSLock()
    private var now: EditGuard.Current
    private(set) var writes: [String] = []
    init(_ c: EditGuard.Current) { now = c }
    func read() -> EditGuard.Current { lock.lock(); defer { lock.unlock() }; return now }
    func write(title: String) { lock.lock(); defer { lock.unlock() }; now.title = title; writes.append(title) }
}

final class EditGuardTests: XCTestCase {
    let t0 = Date(timeIntervalSince1970: 1_793_000_000)
    lazy var base = EditGuard.Current(title: "Dentist", start: t0, end: t0.addingTimeInterval(3600), allDay: false,
                                      timeZone: "America/New_York", location: "Main St", notes: "Bring forms",
                                      url: nil, calendarId: "cal-1", alertMinutes: [15])
    let fmt: ISO8601DateFormatter = { let f = ISO8601DateFormatter(); f.formatOptions = [.withInternetDateTime]; return f }()
    func parse(_ s: String) -> Date? { fmt.date(from: s) }
    func iso(_ d: Date) -> String { fmt.string(from: d) }
    var seen: [String: Any] { ["title": base.title, "start": iso(base.start), "end": iso(base.end)] }
    var lockURL: URL { FileManager.default.temporaryDirectory.appendingPathComponent("edit-guard-\(UUID().uuidString).lock") }

    func testShapeRequiresTitleStartEndAndProtectsOverwrittenFields() {
        XCTAssertNil(EditGuard.shapeProblem(seen, fields: ["start": "x", "end": "y"]))   // move/resize
        XCTAssertNil(EditGuard.shapeProblem(seen, fields: ["title": "Checkup"]))
        XCTAssertNil(EditGuard.shapeProblem(seen, fields: nil))                          // delete
        XCTAssertNotNil(EditGuard.shapeProblem(nil, fields: nil))
        XCTAssertNotNil(EditGuard.shapeProblem(["title": "Dentist"], fields: nil))
        XCTAssertNotNil(EditGuard.shapeProblem(["title": "Dentist", "start": "", "end": "e"], fields: nil))
        XCTAssertNotNil(EditGuard.shapeProblem(["title": 5, "start": "s", "end": "e"], fields: nil))
        XCTAssertNotNil(EditGuard.shapeProblem(seen.merging(["notes": "x"]) { $1 }, fields: nil), "full notes are not a snapshot key")
        for (field, key) in [("location", "location"), ("notes", "notesDigest"), ("calendar", "calendarId"), ("url", "url"),
                             ("alertMinutes", "alertMinutes"), ("allDay", "allDay"), ("timeZone", "timeZone")] {
            let p = EditGuard.shapeProblem(seen, fields: [field: "x"])
            XCTAssertTrue(p?.contains("expect.\(key)") == true, "\(field): \(p ?? "nil")")
        }
        var full = seen
        full["location"] = NSNull(); full["notesDigest"] = EditGuard.notesDigest(nil); full["calendarId"] = "cal-1"
        full["url"] = NSNull(); full["alertMinutes"] = [15]; full["allDay"] = false; full["timeZone"] = NSNull()
        XCTAssertNil(EditGuard.shapeProblem(full, fields: ["location": "", "notes": "", "calendar": "Work", "alertMinutes": -1]))
        XCTAssertNotNil(EditGuard.shapeProblem(full.merging(["allDay": 1]) { $1 }, fields: nil))
        XCTAssertNotNil(EditGuard.shapeProblem(full.merging(["notesDigest": "abc"]) { $1 }, fields: nil))
        XCTAssertNotNil(EditGuard.shapeProblem(full.merging(["alertMinutes": [true]]) { $1 }, fields: nil))
        XCTAssertNotNil(EditGuard.shapeProblem(full.merging(["calendarId": ""]) { $1 }, fields: nil))
    }

    func testChangesNameEachDifferenceAndNothingElse() {
        var full = seen
        full["location"] = "Main St"; full["notesDigest"] = EditGuard.notesDigest("Bring forms"); full["calendarId"] = "cal-1"
        full["url"] = NSNull(); full["alertMinutes"] = [15]; full["allDay"] = false; full["timeZone"] = "America/New_York"
        XCTAssertEqual(EditGuard.changes(full, current: base, parseDate: parse), [])
        var now = base
        now.title = "Dentist (moved)"; now.start = t0.addingTimeInterval(1800); now.location = "Elm St"; now.notes = "Bring forms + ID"
        now.calendarId = "cal-2"; now.alertMinutes = [30]; now.url = "https://x"; now.timeZone = nil; now.allDay = true
        XCTAssertEqual(EditGuard.changes(full, current: now, parseDate: parse),
                       ["title", "start", "allDay", "timeZone", "location", "notesDigest", "url", "calendarId", "alertMinutes"])
        // Only keys that were sent are compared.
        XCTAssertEqual(EditGuard.changes(seen, current: now, parseDate: parse), ["title", "start"])
        // Same instant in another offset, sub-second noise, empty == none, alert order.
        var same = full
        let offset = ISO8601DateFormatter(); offset.formatOptions = [.withInternetDateTime]; offset.timeZone = TimeZone(secondsFromGMT: -5 * 3600)
        same["start"] = offset.string(from: t0)
        XCTAssertNotEqual(same["start"] as? String, iso(t0))
        same["alertMinutes"] = [30, 15]
        var drift = base; drift.start = t0.addingTimeInterval(0.4); drift.alertMinutes = [15, 30]
        XCTAssertEqual(EditGuard.changes(same, current: drift, parseDate: parse), [])
        var blank = seen; blank["location"] = ""
        var none = base; none.location = nil
        XCTAssertEqual(EditGuard.changes(blank, current: none, parseDate: parse), [])
        var junk = seen; junk["start"] = "not a date"
        XCTAssertEqual(EditGuard.changes(junk, current: base, parseDate: parse), ["start"], "unreadable dates count as changed")
        XCTAssertTrue(EditGuard.conflictMessage(["title", "notesDigest"]).contains("(title, notes)"))
        XCTAssertTrue(EditGuard.conflictMessage(["title"]).contains("Nothing was changed"))
    }

    func testNotesDigestCoversTheWholeNoteEvenPastThePreview() {
        XCTAssertEqual(EditGuard.notesDigest(nil), EditGuard.notesDigest(""))
        let prefix = String(repeating: "a", count: EditGuard.notesPreviewLimit)
        XCTAssertNotEqual(EditGuard.notesDigest(prefix + "old tail"), EditGuard.notesDigest(prefix + "new tail"))
        XCTAssertEqual(EditGuard.notesDigest("x").count, 64)
        XCTAssertFalse(EditGuard.notesArePreview(prefix))
        XCTAssertTrue(EditGuard.notesArePreview(prefix + "b"))
    }

    func testTruncatedNotesAreNeverOverwrittenButOtherFieldsStillSave() throws {
        let long = String(repeating: "n", count: EditGuard.notesPreviewLimit) + " and the rest"
        var now = base; now.notes = long
        var ex = seen; ex["notesDigest"] = EditGuard.notesDigest(long)   // even the right digest: client saw only a preview
        var wrote = 0
        XCTAssertThrowsError(try EditGuard.guarded(expect: ex, fields: ["notes": "short"], lock: lockURL, parseDate: parse,
                                                   resolve: { (now, ()) }, write: { wrote += 1 })) {
            XCTAssertEqual(($0 as? EditGuard.Failure)?.code, "bad_request")
            XCTAssertTrue(($0 as? EditGuard.Failure)?.message.contains("Calendar on the Mac") == true)
        }
        try EditGuard.guarded(expect: seen, fields: ["title": "Checkup"], lock: lockURL, parseDate: parse,
                              resolve: { (now, ()) }, write: { wrote += 1 })
        XCTAssertEqual(wrote, 1)
        // A note changed past the preview after review is a conflict, not a silent overwrite.
        var edited = now; edited.notes = long + " (edited on the Mac)"
        XCTAssertThrowsError(try EditGuard.guarded(expect: ex, fields: ["title": "Checkup"], lock: lockURL, parseDate: parse,
                                                   resolve: { (edited, ()) }, write: { wrote += 1 })) {
            XCTAssertEqual(($0 as? EditGuard.Failure)?.code, "changed")
        }
        XCTAssertEqual(wrote, 1)
    }

    func testStaleEditIsRefusedOnceWithoutRetry() {
        var resolves = 0, writes = 0
        var now = base; now.title = "Dentist – moved by phone"
        XCTAssertThrowsError(try EditGuard.guarded(expect: seen, fields: ["end": iso(t0.addingTimeInterval(7200))], lock: lockURL,
                                                   parseDate: parse, resolve: { resolves += 1; return (now, ()) },
                                                   write: { writes += 1 })) { err in
            XCTAssertEqual((err as? EditGuard.Failure)?.code, "changed")
            XCTAssertTrue((err as? EditGuard.Failure)?.message.contains("(title)") == true)
        }
        XCTAssertEqual(resolves, 1); XCTAssertEqual(writes, 0)
        // A malformed snapshot is refused before the event is even looked up.
        XCTAssertThrowsError(try EditGuard.guarded(expect: ["title": "Dentist"], fields: ["title": "x"], lock: lockURL, parseDate: parse,
                                                   resolve: { resolves += 1; return (now, ()) }, write: { writes += 1 }))
        XCTAssertEqual(resolves, 1); XCTAssertEqual(writes, 0)
    }

    func testExactOccurrenceNeverFallsBackToAnotherInTheSeries() {
        struct Occ { let id: String; let start: Date }
        let day: TimeInterval = 86_400
        let series = (0..<3).map { Occ(id: "R1", start: t0.addingTimeInterval(Double($0) * 7 * day)) }
        let other = Occ(id: "X9", start: t0.addingTimeInterval(7 * day))
        let all = series + [other]
        let pick = { (id: String, at: Date) in EditGuard.exactOccurrence(all, id: id, at: at, idOf: { $0.id }, startOf: { $0.start }) }
        XCTAssertEqual(pick("R1", t0.addingTimeInterval(7 * day))?.start, series[1].start, "the second week, not the first")
        XCTAssertEqual(pick("R1", t0.addingTimeInterval(7 * day + 0.5))?.start, series[1].start)
        XCTAssertNil(pick("R1", t0.addingTimeInterval(7 * day + 1800)), "a moved occurrence is not replaced by a neighbour")
        XCTAssertNil(pick("R1", t0.addingTimeInterval(-7 * day)))
        XCTAssertEqual(pick("X9", series[1].start)?.id, "X9")
        XCTAssertNil(EditGuard.exactOccurrence(series + [series[0]], id: "R1", at: t0, idOf: { $0.id }, startOf: { $0.start }), "ambiguous")
    }

    /// Two devices saw the same version and save at once. The check and the write must be one step.
    func testConcurrentEditsFromTheSameSnapshotOnlyOneWins() {
        func race(guardedWrite: Bool) -> (FakeEvent, [String]) {
            let ev = FakeEvent(base), lock = lockURL, snapshot = seen
            let results = NSMutableArray()
            let group = DispatchGroup()
            for title in ["From Windows", "From Hermes"] {
                DispatchQueue.global().async(group: group) {
                    let slowWrite = { usleep(150_000); ev.write(title: title) }
                    do {
                        if guardedWrite {
                            try EditGuard.guarded(expect: snapshot, fields: ["title": title], lock: lock, parseDate: self.parse,
                                                  resolve: { (ev.read(), ()) }, write: slowWrite)
                        } else if EditGuard.changes(snapshot, current: ev.read(), parseDate: self.parse).isEmpty {
                            slowWrite()
                        }
                        results.add("ok")
                    } catch {
                        results.add((error as? EditGuard.Failure)?.code ?? "error")
                    }
                }
            }
            group.wait()
            return (ev, results.compactMap { $0 as? String }.sorted())
        }
        let (unguarded, _) = race(guardedWrite: false)
        XCTAssertEqual(unguarded.writes.count, 2, "control: an unlocked check-then-write loses an update")
        let (ev, codes) = race(guardedWrite: true)
        XCTAssertEqual(ev.writes.count, 1)
        XCTAssertEqual(codes, ["changed", "ok"])
    }

    func testBusyLockRefusesInsteadOfWaitingForever() throws {
        let url = lockURL
        let holding = expectation(description: "held"), release = DispatchSemaphore(value: 0)
        DispatchQueue.global().async {
            try? EditLock.withLock(at: url, timeout: 1) { holding.fulfill(); release.wait() }
        }
        wait(for: [holding], timeout: 2)
        var wrote = false
        XCTAssertThrowsError(try EditGuard.guarded(expect: seen, fields: ["title": "x"], lock: url, lockTimeout: 0.1, parseDate: parse,
                                                   resolve: { (self.base, ()) }, write: { wrote = true })) {
            XCTAssertEqual(($0 as? EditGuard.Failure)?.code, "busy")
        }
        XCTAssertFalse(wrote)
        release.signal()
        try EditGuard.guarded(expect: seen, fields: ["title": "x"], lock: url, lockTimeout: 2, parseDate: parse,
                              resolve: { (self.base, ()) }, write: { wrote = true })
        XCTAssertTrue(wrote)
    }
}
