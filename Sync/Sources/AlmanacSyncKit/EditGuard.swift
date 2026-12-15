import Foundation
#if canImport(CryptoKit)
import CryptoKit
#endif

/// Conflict protection for calendar edits from the Hermes panel, the agent tools and paired devices
/// (DEVELOPMENT.md, DEVELOPMENT.md).
///
/// Every update and delete carries `expect`, the event as the user last saw it. Almanac locks out other Almanac
/// edits, looks up the exact occurrence, compares it with `expect` and refuses with `changed` if anything differs
/// that the edit depends on or overwrites. There is no fallback to another occurrence and no automatic retry: the
/// caller warns the user and keeps their draft.
public enum EditGuard {
    /// Always required: what the user reviewed.
    public static let requiredKeys: Set<String> = ["title", "start", "end"]
    /// Optional snapshot keys. Each one protects the event fields that would overwrite it.
    public static let optionalKeys: Set<String> = ["allDay", "timeZone", "location", "notesDigest", "url", "calendarId", "alertMinutes"]
    public static var allowedKeys: Set<String> { requiredKeys.union(optionalKeys) }
    /// The snapshot key an update must send for each field it changes.
    public static let protectingKey: [String: String] = [
        "title": "title", "start": "start", "end": "end", "durationMinutes": "end", "allDay": "allDay",
        "timeZone": "timeZone", "location": "location", "notes": "notesDigest", "url": "url",
        "calendar": "calendarId", "calendarId": "calendarId", "alertMinutes": "alertMinutes",
    ]
    /// Notes longer than this many characters are only ever returned as a preview, so no client has seen them whole.
    public static let notesPreviewLimit = 2000

    static let labels: [String: String] = [
        "title": "title", "start": "start", "end": "end", "allDay": "all-day setting", "timeZone": "time zone",
        "location": "location", "notesDigest": "notes", "url": "link", "calendarId": "calendar", "alertMinutes": "alerts",
    ]
    static let order = ["title", "start", "end", "allDay", "timeZone", "location", "notesDigest", "url", "calendarId", "alertMinutes"]

    public struct Failure: Error, Equatable, Sendable {
        public var code: String
        public var message: String
        public init(_ code: String, _ message: String) { self.code = code; self.message = message }
    }

    /// The event as Almanac sees it now.
    public struct Current: Sendable {
        public var title: String
        public var start: Date
        public var end: Date
        public var allDay: Bool
        public var timeZone: String?
        public var location: String?
        public var notes: String?
        public var url: String?
        public var calendarId: String
        public var alertMinutes: [Int]
        public init(title: String, start: Date, end: Date, allDay: Bool = false, timeZone: String? = nil, location: String? = nil,
                    notes: String? = nil, url: String? = nil, calendarId: String = "", alertMinutes: [Int] = []) {
            self.title = title; self.start = start; self.end = end; self.allDay = allDay; self.timeZone = timeZone
            self.location = location; self.notes = notes; self.url = url; self.calendarId = calendarId; self.alertMinutes = alertMinutes
        }
    }

    /// Fingerprint of the full notes, so a client that only saw a preview can still prove which notes it saw.
    /// No notes and empty notes are the same.
    public static func notesDigest(_ notes: String?) -> String {
        let data = Data((notes ?? "").utf8)
        #if canImport(CryptoKit)
        return SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
        #else
        fatalError("EditGuard.notesDigest needs CryptoKit")
        #endif
    }

    /// Whether `get` returns only a preview of these notes.
    public static func notesArePreview(_ notes: String?) -> Bool { (notes ?? "").count > notesPreviewLimit }

    /// Checks the shape of `expect`, and that every field an update changes is protected. Nil when fine.
    public static func shapeProblem(_ expect: Any?, fields: [String: Any]?) -> String? {
        guard let ex = expect as? [String: Any], requiredKeys.isSubset(of: ex.keys) else {
            return "Edits need expect {title, start, end}: the event as it was last seen."
        }
        let extra = Set(ex.keys).subtracting(allowedKeys)
        guard extra.isEmpty else { return "expect does not take \(extra.sorted().joined(separator: ", "))." }
        guard ex["title"] is String, let s = ex["start"] as? String, let e = ex["end"] as? String,
              !s.isEmpty, !e.isEmpty, s.count <= 64, e.count <= 64 else {
            return "expect.title, start and end must be text."
        }
        for k in ["timeZone", "location", "url"] where ex[k] != nil {
            guard ex[k] is NSNull || ex[k] is String else { return "expect.\(k) must be text or null." }
        }
        if let a = ex["allDay"], !isBool(a) { return "expect.allDay must be true or false." }
        if let c = ex["calendarId"] {
            guard let c = c as? String, !c.isEmpty, c.count <= 500 else { return "expect.calendarId must be a calendar id." }
        }
        if let d = ex["notesDigest"] {
            guard let d = d as? String, d.count == 64, d.allSatisfy({ $0.isHexDigit && !$0.isUppercase }) else {
                return "expect.notesDigest must be the notesDigest from the event's details."
            }
        }
        if let a = ex["alertMinutes"] {
            guard let list = a as? [Any], list.count <= 50, list.allSatisfy({ !isBool($0) && ($0 as? Int) != nil }) else {
                return "expect.alertMinutes must be a list of minutes."
            }
        }
        for k in (fields ?? [:]).keys.sorted() {
            if let key = protectingKey[k], ex[key] == nil {
                return "Changing \(k) needs expect.\(key) as last seen, so a change made meanwhile isn't overwritten."
            }
        }
        return nil
    }

    /// Snapshot keys whose value differs from the event now, in a fixed order. Unreadable dates count as changed.
    public static func changes(_ expect: [String: Any], current c: Current, parseDate: (String) -> Date?) -> [String] {
        func text(_ v: Any?) -> String? { (v as? String).flatMap { $0.isEmpty ? nil : $0 } }
        func sameDate(_ v: Any?, _ d: Date) -> Bool { (v as? String).flatMap(parseDate).map { abs($0.timeIntervalSince(d)) < 1 } ?? false }
        var out: [String] = []
        for k in order where expect[k] != nil {
            let v = expect[k]
            let same: Bool
            switch k {
            case "title": same = (v as? String) == c.title
            case "start": same = sameDate(v, c.start)
            case "end": same = sameDate(v, c.end)
            case "allDay": same = (v as? Bool) == c.allDay
            case "timeZone": same = text(v) == text(c.timeZone)
            case "location": same = text(v) == text(c.location)
            case "url": same = text(v) == text(c.url)
            case "notesDigest": same = (v as? String) == notesDigest(c.notes)
            case "calendarId": same = (v as? String) == c.calendarId
            case "alertMinutes": same = ((v as? [Int]) ?? []).sorted() == c.alertMinutes.sorted()
            default: same = false
            }
            if !same { out.append(k) }
        }
        return out
    }

    public static func conflictMessage(_ changed: [String]) -> String {
        let what = changed.compactMap { labels[$0] }.joined(separator: ", ")
        return "This event was changed elsewhere after it was reviewed (\(what.isEmpty ? "details" : what)). "
            + "Nothing was changed. Reload it to see the latest version, then make the edit again."
    }

    /// The single candidate with this id whose start is this occurrence (within a second), or nil. Never a near match.
    public static func exactOccurrence<T>(_ candidates: [T], id: String, at occurrence: Date,
                                          idOf: (T) -> String, startOf: (T) -> Date) -> T? {
        let hits = candidates.filter { idOf($0) == id && abs(startOf($0).timeIntervalSince(occurrence)) < 1 }
        return hits.count == 1 ? hits[0] : nil
    }

    /// The whole guarded write: validate, lock, resolve the exact item, compare, then write. Throws `Failure`
    /// (`bad_request`, `changed`, `busy`) or whatever `resolve`/`write` throw. Nothing is retried.
    public static func guarded<R, T>(expect: Any?, fields: [String: Any]?, lock: URL, lockTimeout: TimeInterval = 10,
                                     parseDate: (String) -> Date?,
                                     resolve: () throws -> (Current, R), write: (R) throws -> T) throws -> T {
        if let p = shapeProblem(expect, fields: fields) { throw Failure("bad_request", p) }
        let ex = expect as! [String: Any]
        return try EditLock.withLock(at: lock, timeout: lockTimeout) {
            let (now, item) = try resolve()
            let changed = changes(ex, current: now, parseDate: parseDate)
            guard changed.isEmpty else { throw Failure("changed", conflictMessage(changed)) }
            if fields?["notes"] != nil, notesArePreview(now.notes) {
                throw Failure("bad_request", "These notes are longer than Almanac can show here (\(now.notes?.count ?? 0) characters), "
                              + "so they can only be edited in Calendar on the Mac. Nothing was changed.")
            }
            return try write(item)
        }
    }

    static func isBool(_ v: Any) -> Bool {
        guard let n = v as? NSNumber else { return false }
        return CFGetTypeID(n) == CFBooleanGetTypeID()
    }
}

/// One Almanac edit at a time across processes (the Hermes bridge and the sync service each launch Almanac,
/// up to two at once). An advisory `flock`, released when the body ends or the process exits.
public enum EditLock {
    public static func withLock<T>(at url: URL, timeout: TimeInterval, _ body: () throws -> T) throws -> T {
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true,
                                                 attributes: [.posixPermissions: 0o700])
        let fd = open(url.path, O_RDWR | O_CREAT | O_CLOEXEC, 0o600)
        guard fd >= 0 else { throw EditGuard.Failure("busy", "Almanac couldn't start the change. Nothing was changed.") }
        defer { close(fd) }
        let deadline = Date().addingTimeInterval(timeout)
        while flock(fd, LOCK_EX | LOCK_NB) != 0 {
            guard Date() < deadline else {
                throw EditGuard.Failure("busy", "Another change to this calendar is still being saved. Nothing was changed; try again in a moment.")
            }
            usleep(20_000)
        }
        defer { flock(fd, LOCK_UN) }
        return try body()
    }
}
