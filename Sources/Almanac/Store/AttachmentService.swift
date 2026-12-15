import AppKit
import Foundation
import UniformTypeIdentifiers

/// Observable wrapper around `AttachmentStore` (DEVELOPMENT.md §4). Files are copied into
/// ~/Library/Application Support/Almanac/Attachments; demo mode uses a temp folder wiped at launch and quit.
@MainActor @Observable final class AttachmentService {
    @ObservationIgnored private let backing: AttachmentStore
    @ObservationIgnored let isDemo: Bool
    private(set) var version = 0
    var lastError: String?

    init(demo: Bool) {
        isDemo = demo
        let fm = FileManager.default
        let root: URL
        if demo {
            root = fm.temporaryDirectory.appendingPathComponent("AlmanacDemoAttachments", isDirectory: true)
            try? fm.removeItem(at: root)
            NotificationCenter.default.addObserver(forName: NSApplication.willTerminateNotification, object: nil, queue: nil) { _ in
                try? FileManager.default.removeItem(at: root)
            }
        } else {
            let support = fm.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            root = support.appendingPathComponent("Almanac/Attachments", isDirectory: true)
        }
        backing = AttachmentStore(root: root)
        if !demo {
            DistributedNotificationCenter.default().addObserver(forName: HermesCommand.attachmentsChanged, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated {
                    self?.backing.reload()
                    self?.version += 1
                }
            }
        }
    }

    var rootURL: URL { backing.root }

    /// EventKit's calendarItemIdentifier: stable on this Mac and shared by every occurrence of a series.
    /// (The external UID can still change right after a new event is first synced.)
    static func key(_ e: CalEvent) -> String { e.itemID }

    func list(for e: CalEvent) -> [AttachmentRecord] {
        _ = version
        return backing.list(Self.key(e))
    }

    func url(of r: AttachmentRecord, for e: CalEvent) -> URL { backing.url(of: r, eventKey: Self.key(e)) }

    /// Copies each file; returns how many were added. Errors (size limit, unreadable) go to `lastError`.
    @discardableResult
    func add(_ urls: [URL], to e: CalEvent) -> Int {
        add(urls, eventKey: Self.key(e))
    }

    @discardableResult
    func add(_ urls: [URL], eventKey: String) -> Int {
        var added = 0
        var errors: [String] = []
        for u in urls {
            let scoped = u.startAccessingSecurityScopedResource()
            defer { if scoped { u.stopAccessingSecurityScopedResource() } }
            do { try backing.add(file: u, to: eventKey); added += 1 } catch { errors.append(error.localizedDescription) }
        }
        lastError = errors.isEmpty ? nil : errors.joined(separator: "\n")
        version += 1
        return added
    }

    func remove(_ r: AttachmentRecord, from e: CalEvent) {
        do { try backing.remove(r, from: Self.key(e)) } catch { lastError = error.localizedDescription }
        version += 1
    }

    func removeAll(for e: CalEvent) {
        try? backing.removeAll(for: Self.key(e))
        version += 1
    }

    func open(_ r: AttachmentRecord, for e: CalEvent) { NSWorkspace.shared.open(url(of: r, for: e)) }

    func reveal(_ r: AttachmentRecord, for e: CalEvent) {
        NSWorkspace.shared.activateFileViewerSelecting([url(of: r, for: e)])
    }

    func icon(_ r: AttachmentRecord, for e: CalEvent) -> NSImage { NSWorkspace.shared.icon(forFile: url(of: r, for: e).path) }

    /// Standard open panel; multiple files.
    func chooseFiles() -> [URL] {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = true
        panel.prompt = "Attach"
        panel.message = "25 MB per file. Stored on this Mac. Authenticated remote Hermes panel users can download the full file."
        return panel.runModal() == .OK ? panel.urls : []
    }
}
