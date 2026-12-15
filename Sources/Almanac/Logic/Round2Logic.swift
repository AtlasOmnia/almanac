import CryptoKit
import Darwin
import Foundation

// Round 2 (DEVELOPMENT.md): resize handle, reminders on the calendar, 1–14 day view, attachments.
// Pure logic only, so it is shared with the unit tests.

// MARK: - §1 Resize handle

enum ResizeHandle {
    /// Height of the bottom-edge hit area: 10 pt, but at least 6 pt and never more than a third of a short block.
    static func zoneHeight(blockHeight: Double) -> Double {
        blockHeight < 20 ? max(6, blockHeight / 3) : 10
    }

    static func isInZone(y: Double, blockHeight: Double) -> Bool {
        y >= blockHeight - zoneHeight(blockHeight: blockHeight) && y <= blockHeight
    }

    /// Only writable events that end inside this column can be resized here.
    static func allowed(editable: Bool, isAllDay: Bool, continuesAfter: Bool) -> Bool {
        editable && !isAllDay && !continuesAfter
    }

    /// New end for a bottom-edge drag of `deltaPoints`: end-only, 15-min snap, 15-min minimum.
    static func newEnd(start: Date, end: Date, deltaPoints: Double, hourHeight: Double) -> Date {
        let minutes = DragMath.snappedMinutes(deltaPoints / hourHeight * 60)
        return DragMath.resized(start: start, end: end, minutes: minutes)
    }
}

// MARK: - §2 Reminders on the calendar

struct PlacedReminder: Identifiable, Hashable {
    enum Slot: Hashable { case timed(minuteOfDay: Double), allDay }
    let reminder: ReminderItem
    let day: Date          // start of the day it is shown on
    let slot: Slot
    let overdue: Bool
    var id: String { reminder.id }
    /// Shown as 30 minutes tall in the time grid (visual only).
    static let gridMinutes = 30.0
}

enum ReminderPlacement {
    static func isOverdue(_ r: ReminderItem, now: Date, calendar: Calendar = .current) -> Bool {
        guard let due = r.due else { return false }
        return r.dueHasTime ? due < now : calendar.startOfDay(for: due) < calendar.startOfDay(for: now)
    }

    /// Where each incomplete, dated reminder appears among `days`. Overdue ones move to today (all-day row);
    /// undated ones never appear. `enabled == false` hides everything.
    static func place(_ reminders: [ReminderItem], days: [Date], now: Date = Date(),
                      enabled: Bool = true, calendar: Calendar = .current) -> [PlacedReminder] {
        guard enabled else { return [] }
        let starts = Set(days.map { calendar.startOfDay(for: $0) })
        let today = calendar.startOfDay(for: now)
        var out: [PlacedReminder] = []
        for r in reminders {
            guard let due = r.due else { continue }
            if isOverdue(r, now: now, calendar: calendar) {
                if starts.contains(today) { out.append(PlacedReminder(reminder: r, day: today, slot: .allDay, overdue: true)) }
                continue
            }
            let day = calendar.startOfDay(for: due)
            guard starts.contains(day) else { continue }
            let slot: PlacedReminder.Slot = r.dueHasTime ? .timed(minuteOfDay: due.timeIntervalSince(day) / 60) : .allDay
            out.append(PlacedReminder(reminder: r, day: day, slot: slot, overdue: false))
        }
        return out.sorted { a, b in
            if a.day != b.day { return a.day < b.day }
            if a.overdue != b.overdue { return a.overdue }
            return (a.reminder.due ?? .distantPast) < (b.reminder.due ?? .distantPast)
        }
    }
}

// MARK: - §3 1–14 day view

enum DaySpan {
    static let range = 1...14
    static let defaultCount = 3

    static func clamp(_ n: Int) -> Int { min(max(n, range.lowerBound), range.upperBound) }

    /// N consecutive days starting at `start` (its start of day).
    static func days(from start: Date, count: Int, calendar: Calendar = .current) -> [Date] {
        let s = calendar.startOfDay(for: start)
        return (0..<clamp(count)).compactMap { calendar.date(byAdding: .day, value: $0, to: s) }
    }

    static func step(_ date: Date, count: Int, direction: Int, calendar: Calendar = .current) -> Date {
        calendar.date(byAdding: .day, value: clamp(count) * direction, to: date) ?? date
    }

    /// Column width, honoring a minimum: when the columns don't fit, the grid scrolls sideways.
    static func columnWidth(available: Double, count: Int, minimum: Double) -> (width: Double, scrolls: Bool) {
        let n = Double(clamp(count))
        let fit = available / n
        return fit >= minimum ? (fit, false) : (minimum, true)
    }
}

// MARK: - §4 Attachments (local copies)

struct AttachmentRecord: Codable, Hashable, Identifiable {
    var id: String
    var fileName: String
    var storedName: String
    var byteCount: Int64
    var contentType: String
    var addedAt: Date
}

enum AttachmentError: LocalizedError, Equatable {
    case tooLarge(String, Int64), unreadable(String)
    var errorDescription: String? {
        switch self {
        case .tooLarge(let name, let size):
            "“\(name)” is \(ByteCountFormatter.string(fromByteCount: size, countStyle: .file)). Files must be 25 MB or smaller."
        case .unreadable(let name): "“\(name)” couldn’t be read."
        }
    }
}

/// Stores copies of attached files under `root/<sha256(eventKey)>/` with an `index.json` at `root`.
/// Per-device only; not synced.
final class AttachmentStore {
    static let maxBytes: Int64 = 25 * 1024 * 1024
    let root: URL
    private let fm = FileManager.default
    private let localLock = NSLock()

    /// Every snapshot is fresh; callers must not use a cached index for a later mutation.
    var index: [String: [AttachmentRecord]] { (try? withStoreLock { try readIndex() }) ?? [:] }

    init(root: URL) {
        self.root = root
        reload()
    }

    /// Retained for notification callers. Reads no longer rely on a process-local cache.
    func reload() { _ = index }

    private var indexURL: URL { root.appendingPathComponent("index.json") }

    /// Lock a stable inode, NOT index.json (atomic saves replace that inode). Never unlink this
    /// file on release: a waiter could otherwise lock the old inode while a newcomer locks a new one.
    /// NSLock also protects concurrent calls on this instance; flock covers other instances/processes.
    private func withStoreLock<T>(_ body: () throws -> T) throws -> T {
        localLock.lock()
        defer { localLock.unlock() }
        try fm.createDirectory(at: root, withIntermediateDirectories: true)
        let fd = root.appendingPathComponent(".attachments.lock").withUnsafeFileSystemRepresentation {
            Darwin.open($0!, O_CREAT | O_RDWR | O_CLOEXEC, mode_t(0o600))
        }
        guard fd >= 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        defer { Darwin.close(fd) }
        while flock(fd, LOCK_EX) != 0 {
            guard errno == EINTR else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        }
        defer { _ = flock(fd, LOCK_UN) }
        return try body()
    }

    /// Only absence means an empty store. A corrupt/unreadable index must never be overwritten
    /// by a mutation pretending it was empty. Nonthrowing list/reload retain their empty fallback.
    private func readIndex() throws -> [String: [AttachmentRecord]] {
        let data: Data
        do { data = try Data(contentsOf: indexURL) }
        catch let error as CocoaError where error.code == .fileReadNoSuchFile { return [:] }
        let dec = JSONDecoder()
        dec.dateDecodingStrategy = .iso8601
        return try dec.decode([String: [AttachmentRecord]].self, from: data)
    }

    static func folderName(for eventKey: String) -> String {
        SHA256.hash(data: Data(eventKey.utf8)).map { String(format: "%02x", $0) }.joined()
    }

    func folder(for eventKey: String) -> URL { root.appendingPathComponent(Self.folderName(for: eventKey), isDirectory: true) }

    func list(_ eventKey: String) -> [AttachmentRecord] { index[eventKey] ?? [] }

    func url(of record: AttachmentRecord, eventKey: String) -> URL {
        folder(for: eventKey).appendingPathComponent(record.storedName)
    }

    /// No path separators or leading dots, at most 120 characters (extension kept), never empty.
    static func sanitize(_ name: String) -> String {
        var s = name.replacingOccurrences(of: "/", with: "-").replacingOccurrences(of: "\\", with: "-")
            .replacingOccurrences(of: ":", with: "-")
        s = String(s.unicodeScalars.filter { !CharacterSet.controlCharacters.contains($0) }.map(Character.init))
        while s.hasPrefix(".") { s.removeFirst() }
        s = s.trimmingCharacters(in: .whitespaces)
        if s.isEmpty { s = "file" }
        if s.count > 120 {
            let ext = (s as NSString).pathExtension
            if !ext.isEmpty && ext.count <= 10 {
                s = String((s as NSString).deletingPathExtension.prefix(120 - ext.count - 1)) + "." + ext
            } else {
                s = String(s.prefix(120))
            }
        }
        return s
    }

    /// "a.pdf" → "a (2).pdf" → "a (3).pdf" … until unused.
    static func uniqueName(_ name: String, existing: Set<String>) -> String {
        guard existing.contains(name) else { return name }
        let ext = (name as NSString).pathExtension
        let base = ext.isEmpty ? name : (name as NSString).deletingPathExtension
        var n = 2
        while true {
            let candidate = ext.isEmpty ? "\(base) (\(n))" : "\(base) (\(n)).\(ext)"
            if !existing.contains(candidate) { return candidate }
            n += 1
        }
    }

    @discardableResult
    func add(file source: URL, to eventKey: String, now: Date = Date()) throws -> AttachmentRecord {
        try withStoreLock {
            var next = try readIndex()
            let display = Self.sanitize(source.lastPathComponent)
            let attrs = try? fm.attributesOfItem(atPath: source.path)
            guard let size = (attrs?[.size] as? NSNumber)?.int64Value else { throw AttachmentError.unreadable(display) }
            guard size <= Self.maxBytes else { throw AttachmentError.tooLarge(display, size) }
            let dir = folder(for: eventKey)
            try fm.createDirectory(at: dir, withIntermediateDirectories: true)
            // Include disk entries too: do not overwrite a surviving, unindexed copy.
            let existing = Set((next[eventKey] ?? []).map(\.storedName))
                .union(try fm.contentsOfDirectory(atPath: dir.path))
            let stored = Self.uniqueName(display, existing: existing)
            let destination = dir.appendingPathComponent(stored)
            do { try fm.copyItem(at: source, to: destination) }
            catch {
                try? fm.removeItem(at: destination)
                throw AttachmentError.unreadable(display)
            }
            let ext = (stored as NSString).pathExtension.lowercased()
            let record = AttachmentRecord(id: UUID().uuidString, fileName: stored, storedName: stored, byteCount: size,
                                          contentType: ext.isEmpty ? "data" : ext, addedAt: now)
            next[eventKey, default: []].append(record)
            do { try save(next) }
            catch {
                // Do not leave an unindexed copy (or mutate any cached snapshot) on failed commit.
                try fm.removeItem(at: destination)
                throw error
            }
            return record
        }
    }

    func remove(_ record: AttachmentRecord, from eventKey: String) throws {
        try withStoreLock {
            var next = try readIndex()
            // Resolve the ID against the locked, current index. A stale UI record may have a
            // filename now owned by a new record; never delete that successor's file.
            guard let current = next[eventKey]?.first(where: { $0.id == record.id }) else { return }
            next[eventKey]?.removeAll { $0.id == current.id }
            if next[eventKey]?.isEmpty == true { next[eventKey] = nil }
            try removeItem(at: url(of: current, eventKey: eventKey), committing: next)
            let dir = folder(for: eventKey)
            if (try? fm.contentsOfDirectory(atPath: dir.path).isEmpty) == true { try? fm.removeItem(at: dir) }
        }
    }

    func removeAll(for eventKey: String) throws {
        try withStoreLock {
            var next = try readIndex()
            next[eventKey] = nil
            try removeItem(at: folder(for: eventKey), committing: next)
        }
    }

    /// Keep removed bytes recoverable until the index commit succeeds. Every cooperating reader
    /// holds the same lock, so none observes this intermediate rename. This is an ordinary-error
    /// rollback, not a crash-recovery journal; abrupt process/disk failure still needs reconciliation.
    private func removeItem(at original: URL, committing next: [String: [AttachmentRecord]]) throws {
        guard fm.fileExists(atPath: original.path) else { try save(next); return }
        let staged = root.appendingPathComponent(".attachment-remove-\(UUID().uuidString)")
        try fm.moveItem(at: original, to: staged)
        do { try save(next) }
        catch {
            try fm.moveItem(at: staged, to: original)
            throw error
        }
        // A cleanup error is surfaced; never silently claim successful physical deletion.
        try fm.removeItem(at: staged)
    }

    private func save(_ next: [String: [AttachmentRecord]]) throws {
        let enc = JSONEncoder()
        enc.dateEncodingStrategy = .iso8601
        enc.outputFormatting = [.prettyPrinted, .sortedKeys]
        try enc.encode(next).write(to: indexURL, options: .atomic)
    }
}
