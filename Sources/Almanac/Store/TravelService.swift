import AppKit
import MapKit
import Observation
import SwiftUI

/// Per-event travel settings (Almanac-only data, persisted locally; synced in a later phase)
/// plus Apple Maps travel estimates.
@MainActor @Observable final class TravelService {
    let prefs: Preferences
    @ObservationIgnored private let fileURL: URL?
    @ObservationIgnored private var inFlight = Set<String>()
    @ObservationIgnored private var homeItem: MKMapItem?

    private(set) var settings: [String: TravelSetting] = [:]
    private(set) var etaCache: [String: Int] = [:]
    private(set) var etaErrors: [String: String] = [:]

    init(prefs: Preferences, demo: Bool) {
        self.prefs = prefs
        if demo {
            fileURL = nil
            settings = DemoData.travelSettings
            return
        }
        let dir = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
            .appendingPathComponent("Almanac", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        fileURL = dir.appendingPathComponent("travel-settings.json")
        if let url = fileURL, let data = try? Data(contentsOf: url),
           let decoded = try? JSONDecoder().decode([String: TravelSetting].self, from: data) {
            settings = decoded
        }
    }

    func setting(for e: CalEvent) -> TravelSetting {
        if let s = settings[e.syncKey] ?? settings[e.itemID] { return s }
        if prefs.autoTravelForLocations, TravelPlanner.needsTravel(e) {
            return TravelSetting(mode: .automatic, transport: prefs.defaultTransport, leaveAlert: false)
        }
        return TravelSetting()
    }

    func set(_ s: TravelSetting, for e: CalEvent) {
        settings[e.itemID] = nil   // older builds stored a duplicate under the device-local ID
        settings[e.syncKey] = (s.mode == .none && s.blockEventItemID == nil) ? nil : s
        persist()
    }

    /// Applies a travel setting received from another device (nil = deleted there).
    func applyRemote(key: String, setting: TravelSetting?) {
        settings[key] = setting
        persist()
    }

    private func persist() {
        if let fileURL, let data = try? JSONEncoder().encode(settings) {
            try? data.write(to: fileURL, options: .atomic)
        }
    }

    /// Travel estimate for display. Automatic estimates are fetched in the background.
    func estimate(for e: CalEvent, dayEvents: [CalEvent]) -> TravelEstimate? {
        let s = setting(for: e)
        switch s.mode {
        case .none:
            return nil
        case .fixed:
            return TravelEstimate(minutes: s.fixedMinutes, transport: s.transport, origin: nil, automatic: false)
        case .automatic:
            guard TravelPlanner.needsTravel(e), let dest = e.location,
                  let origin = TravelPlanner.origin(for: e, dayEvents: dayEvents, home: prefs.homeAddress) else { return nil }
            let key = Self.key(origin, dest, s.transport)
            if let m = etaCache[key] { return TravelEstimate(minutes: m, transport: s.transport, origin: origin, automatic: true) }
            request(key: key, origin: origin, destination: dest, transport: s.transport, arrival: e.start)
            return nil
        }
    }

    func error(for e: CalEvent, dayEvents: [CalEvent]) -> String? {
        let s = setting(for: e)
        guard s.mode == .automatic else { return nil }
        guard !prefs.homeAddress.isEmpty || dayEvents.contains(where: { TravelPlanner.needsTravel($0) && $0.end <= e.start }) else {
            return "Set your home address in Settings → Travel to estimate travel time."
        }
        guard let dest = e.location, let origin = TravelPlanner.origin(for: e, dayEvents: dayEvents, home: prefs.homeAddress) else { return nil }
        return etaErrors[Self.key(origin, dest, s.transport)]
    }

    /// Resolves minutes for a draft (awaits Apple Maps for automatic mode).
    func resolveMinutes(_ setting: TravelSetting, destination: String, start: Date, dayEvents: [CalEvent]) async -> Int? {
        switch setting.mode {
        case .none: return nil
        case .fixed: return setting.fixedMinutes
        case .automatic:
            let probe = CalEvent(itemID: "draft", externalID: nil, title: "", start: start, end: start.addingTimeInterval(60),
                                 location: destination, calendarID: "")
            guard TravelPlanner.needsTravel(probe),
                  let origin = TravelPlanner.origin(for: probe, dayEvents: dayEvents, home: prefs.homeAddress) else { return nil }
            let key = Self.key(origin, destination, setting.transport)
            if let m = etaCache[key] { return m }
            do {
                let m = try await eta(from: origin, to: destination, transport: setting.transport, arrival: start)
                etaCache[key] = m
                return m
            } catch {
                etaErrors[key] = error.localizedDescription
                return nil
            }
        }
    }

    private static func key(_ o: String, _ d: String, _ t: Transport) -> String {
        "\(o.lowercased())→\(d.lowercased())|\(t.rawValue)"
    }

    /// Hermes bridge `travel` op: the same estimate as `estimate(for:dayEvents:)`, but awaits Apple Maps (bounded by
    /// `timeout`) instead of returning "not cached yet". Nothing is persisted; results land in the in-memory cache only.
    func awaitedEstimate(for e: CalEvent, dayEvents: [CalEvent], transport: Transport?, timeout: TimeInterval) async -> TravelBridge.Outcome {
        let plan = TravelBridge.plan(for: e, setting: setting(for: e), dayEvents: dayEvents, home: prefs.homeAddress, transport: transport)
        var cached: Int?
        if case let .automatic(o, d, t, _, _) = plan { cached = etaCache[Self.key(o, d, t)] }
        return await TravelBridge.resolve(plan, start: e.start, cached: cached, timeout: timeout) { [weak self] o, d, t, arrival in
            guard let self else { throw CancellationError() }
            return try await self.fetchETA(from: o, to: d, transport: t, arrival: arrival)
        }
    }

    private func fetchETA(from origin: String, to destination: String, transport: Transport, arrival: Date) async throws -> Int {
        let m = try await eta(from: origin, to: destination, transport: transport, arrival: arrival)
        etaCache[Self.key(origin, destination, transport)] = m
        return m
    }

    private func request(key: String, origin: String, destination: String, transport: Transport, arrival: Date) {
        guard !inFlight.contains(key), etaErrors[key] == nil else { return }
        inFlight.insert(key)
        Task {
            do {
                etaCache[key] = try await eta(from: origin, to: destination, transport: transport, arrival: arrival)
            } catch {
                etaErrors[key] = "Couldn’t estimate travel: \(error.localizedDescription)"
            }
            inFlight.remove(key)
        }
    }

    private func eta(from origin: String, to destination: String, transport: Transport, arrival: Date) async throws -> Int {
        let source = try await mapItem(origin)
        let dest = try await mapItem(destination)
        let req = MKDirections.Request()
        req.source = source
        req.destination = dest
        switch transport {
        case .driving: req.transportType = .automobile
        case .transit: req.transportType = .transit; req.arrivalDate = arrival
        case .walking: req.transportType = .walking
        }
        let resp = try await MKDirections(request: req).calculateETA()
        return max(1, Int((resp.expectedTravelTime / 60).rounded(.up)))
    }

    private func mapItem(_ query: String) async throws -> MKMapItem {
        let r = MKLocalSearch.Request()
        r.naturalLanguageQuery = query
        if query != prefs.homeAddress, let home = try? await homeMapItem() {
            r.region = MKCoordinateRegion(center: home.placemark.coordinate, latitudinalMeters: 80_000, longitudinalMeters: 80_000)
        }
        let resp = try await MKLocalSearch(request: r).start()
        guard let item = resp.mapItems.first else {
            throw NSError(domain: "Almanac", code: 1, userInfo: [NSLocalizedDescriptionKey: "No map result for “\(query)”"])
        }
        return item
    }

    private func homeMapItem() async throws -> MKMapItem? {
        if let homeItem { return homeItem }
        guard !prefs.homeAddress.isEmpty else { return nil }
        let r = MKLocalSearch.Request()
        r.naturalLanguageQuery = prefs.homeAddress
        homeItem = try await MKLocalSearch(request: r).start().mapItems.first
        return homeItem
    }
}

/// User-level event operations that coordinate the calendar store with travel settings.
@MainActor @Observable final class Actions {
    let store: CalendarStore
    let travel: TravelService
    let app: AppState
    let prefs: Preferences
    let attachments: AttachmentService

    init(store: CalendarStore, travel: TravelService, app: AppState, prefs: Preferences) {
        self.store = store
        self.travel = travel
        self.app = app
        self.prefs = prefs
        self.attachments = AttachmentService(demo: store.isDemo)
    }

    private func attempt(_ work: () throws -> Void) {
        do { try work() } catch { store.lastError = error.localizedDescription }
    }

    func move(_ e: CalEvent, minutes: Int, days: Int) {
        let (s, en) = DragMath.moved(start: e.start, end: e.end, minutes: minutes, days: days)
        moveTo(e, start: s, end: en)
    }

    func resize(_ e: CalEvent, minutes: Int) {
        attempt { try store.move(e, start: e.start, end: DragMath.resized(start: e.start, end: e.end, minutes: minutes)) }
    }

    func moveToDay(_ e: CalEvent, day: Date) {
        let (s, en) = DragMath.movedToDay(start: e.start, end: e.end, day: day)
        moveTo(e, start: s, end: en)
    }

    private func moveTo(_ e: CalEvent, start: Date, end: Date) {
        attempt {
            try store.move(e, start: start, end: end)
            // keep a travel block attached to its event
            let setting = travel.setting(for: e)
            if let blockID = setting.blockEventItemID,
               let block = store.events(from: e.start.addingTimeInterval(-6 * 3600), to: e.start.addingTimeInterval(60))
                .first(where: { $0.itemID == blockID }) {
                let delta = start.timeIntervalSince(e.start)
                try store.move(block, start: block.start.addingTimeInterval(delta), end: block.end.addingTimeInterval(delta))
            }
        }
    }

    func duplicate(_ e: CalEvent) { attempt { try store.duplicate(e) } }

    func delete(_ e: CalEvent) {
        attempt {
            let setting = travel.setting(for: e)
            let files = attachments.list(for: e)
            try store.delete(e)
            if let block = setting.blockEventItemID { store.deleteItem(itemID: block) }
            if !files.isEmpty, confirmDeleteAttachments(count: files.count) { attachments.removeAll(for: e) }
        }
    }

    /// Asked after deleting an event that had files attached on this Mac. Smoke runs keep the files.
    private func confirmDeleteAttachments(count: Int) -> Bool {
        guard SmokeTest.outputDir == nil else { return false }
        let alert = NSAlert()
        alert.messageText = count == 1 ? "Also delete the attached file?" : "Also delete the \(count) attached files?"
        alert.informativeText = "This deletes local copies, not files already downloaded from the Hermes panel."
        alert.addButton(withTitle: "Delete Files")
        alert.addButton(withTitle: "Keep")
        return alert.runModal() == .alertFirstButtonReturn
    }

    func completeReminder(_ r: ReminderItem) { store.complete(r) }

    func changeCalendar(_ e: CalEvent, to id: String) { attempt { try store.changeCalendar(e, to: id) } }

    func edit(_ e: CalEvent) { app.editing = EventDraft(editing: e, travel: travel.setting(for: e)) }

    /// Opens the editor prefilled from a template, on the selected day (or a clicked slot).
    func newEvent(from t: EventTemplate, anchor: Date? = nil, anchorHasTime: Bool = false) {
        let calID = t.calendarKey.flatMap { key in store.writableCalendars.first { $0.stableKey == key }?.id }
        app.editing = EventDraft(template: t, anchor: anchor ?? app.selectedDate, anchorHasTime: anchorHasTime, calendarID: calID)
    }

    // MARK: proposals (§3)

    /// The open proposal a hold event belongs to (by the id in its notes, then by item id).
    func proposal(forHold e: CalEvent) -> Proposal? {
        if let id = Proposal.id(inNotes: e.notes), let p = prefs.proposals.first(where: { $0.id == id }) { return p }
        return prefs.proposals.first { $0.holds.contains { $0.itemID == e.itemID } }
    }

    @discardableResult
    func propose(_ p: Proposal, times: [DateInterval]) -> Proposal? {
        do {
            let made = try store.createHolds(p, times: times)
            prefs.proposals.append(made)
            return made
        } catch {
            store.lastError = error.localizedDescription
            return nil
        }
    }

    func confirm(_ hold: CalEvent) {
        guard let p = proposal(forHold: hold) else { return }
        attempt {
            let e = try store.confirmHold(hold, of: p)
            prefs.proposals.removeAll { $0.id == p.id }
            if !p.attendees.isEmpty { app.inviting = e }   // offer the invitation next
        }
    }

    func cancelProposal(_ hold: CalEvent) {
        guard let p = proposal(forHold: hold) else { return }
        store.cancelHolds(p)
        prefs.proposals.removeAll { $0.id == p.id }
    }

    /// "Save as Template…": makes a template from the event and opens it for naming.
    func saveAsTemplate(_ e: CalEvent) {
        app.editingTemplate = EventTemplate.from(e, calendarKey: store.calendarInfo(e.calendarID)?.stableKey)
    }

    func copyDetails(_ e: CalEvent) {
        var lines = [e.title, Fmt.range(start: e.start, end: e.end, allDay: e.isAllDay)]
        if let l = e.location, !l.isEmpty { lines.append(l) }
        if let c = e.conference { lines.append("\(c.service): \(c.url.absoluteString)") }
        if !e.attendees.isEmpty { lines.append("With: " + e.attendees.joined(separator: ", ")) }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(lines.joined(separator: "\n"), forType: .string)
    }

    /// Saves the editor draft, then applies leave-by alerts and travel blocks.
    @discardableResult
    func save(_ draft: EventDraft) async throws -> CalEvent {
        let dayEvents = store.events(onDayOf: draft.start).filter { $0.id != draft.original?.id }
        let minutes = draft.isAllDay ? nil
            : await travel.resolveMinutes(draft.travel, destination: draft.location, start: draft.start, dayEvents: dayEvents)
        let leave = (draft.travel.leaveAlert && minutes != nil) ? minutes! + prefs.leaveBufferMinutes : nil
        let saved = try store.save(draft, leaveAlarmMinutes: leave)

        var setting = draft.travel
        setting.leaveAlarmMinutes = leave
        if let old = setting.blockEventItemID {
            store.deleteItem(itemID: old)
            setting.blockEventItemID = nil
        }
        if setting.blockInCalendar, let m = minutes, setting.mode != .none {
            setting.blockEventItemID = try? store.createTravelBlock(for: saved, minutes: m, transport: setting.transport)
        }
        travel.set(setting, for: saved)
        if !draft.pendingAttachments.isEmpty { attachments.add(draft.pendingAttachments, to: saved) }
        return saved
    }
}
