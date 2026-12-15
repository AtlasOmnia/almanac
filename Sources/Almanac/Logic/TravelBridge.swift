import Foundation

/// Logic behind the Hermes bridge `travel` op (DEVELOPMENT.md): which travel estimate applies to an event,
/// awaiting Apple Maps with a bounded wait, and the JSON the bridge returns. The origin rules are
/// `TravelPlanner`'s; the ETA provider is injected (TravelService passes MapKit, tests pass fakes).
enum TravelBridge {
    static let defaultTimeout: TimeInterval = 15
    static let batchLimit = 25
    /// Whole-request budget for the window form, so it finishes inside the plugin's 30 s bridge timeout.
    static let batchBudget: TimeInterval = 20

    typealias ETAProvider = @Sendable (_ origin: String, _ destination: String, _ transport: Transport, _ arrival: Date) async throws -> Int

    struct BadRequest: LocalizedError {
        let message: String
        var errorDescription: String? { message }
    }

    struct TimeoutError: LocalizedError {
        let seconds: TimeInterval
        var errorDescription: String? { "Apple Maps didn't answer within \(Int(seconds.rounded())) s." }
    }

    // MARK: request

    struct Request {
        enum Target {
            /// `{event: {id, occurrence}}` exactly as `get` takes it.
            case single([String: Any])
            /// `{start, end}`; the bridge parses the dates.
            case window
        }

        let target: Target
        let transport: Transport?
        let timeout: TimeInterval
        let limit: Int

        /// Accepts `{event: {id, occurrence}}` (like `get`) or top-level `{id, occurrence}`, or a `{start, end}` window.
        static func parse(_ req: [String: Any]) throws -> Request {
            let target: Target
            if let ref = req["event"] as? [String: Any] {
                target = .single(ref)
            } else if let id = req["id"] as? String, !id.isEmpty {
                var ref: [String: Any] = ["id": id]
                if let occ = req["occurrence"] { ref["occurrence"] = occ }
                target = .single(ref)
            } else if req["start"] != nil {
                target = .window
            } else {
                throw BadRequest(message: "Pass event {id, occurrence} (from a find result) or a start/end window.")
            }
            let seconds = (req["timeoutSeconds"] as? NSNumber)?.doubleValue ?? defaultTimeout
            let limit = (req["limit"] as? NSNumber)?.intValue ?? batchLimit
            return Request(target: target, transport: try parseTransport(req["transport"]),
                           timeout: min(max(seconds, 1), defaultTimeout), limit: min(max(limit, 1), batchLimit))
        }

        static func parseTransport(_ value: Any?) throws -> Transport? {
            guard let s = (value as? String)?.trimmingCharacters(in: .whitespaces).lowercased(), !s.isEmpty else {
                if value == nil || value is NSNull || value is String { return nil }
                throw BadRequest(message: "transport must be driving, transit or walking.")
            }
            guard let t = Transport(rawValue: s) else { throw BadRequest(message: "transport must be driving, transit or walking.") }
            return t
        }
    }

    // MARK: plan

    enum OriginKind: String { case previousEvent = "previous_event", home, fixed, none }
    enum Source: String { case appleMaps = "apple_maps", fixed, none }

    enum Plan: Equatable {
        case unavailable(reason: String)
        case fixed(minutes: Int, transport: Transport)
        /// `label` is what callers see: the previous event's title, or "home" (never the home address).
        case automatic(origin: String, destination: String, transport: Transport, kind: OriginKind, label: String)
    }

    /// Mirrors `TravelService.estimate`: the event's travel setting decides; automatic uses `TravelPlanner.origin`.
    /// `transport` overrides the setting's transport for automatic estimates (fixed minutes don't depend on it).
    static func plan(for e: CalEvent, setting s: TravelSetting, dayEvents: [CalEvent], home: String, transport: Transport?) -> Plan {
        let locationReason: String? = {
            if TravelPlanner.needsTravel(e) { return nil }
            let loc = e.location?.trimmingCharacters(in: .whitespaces) ?? ""
            if loc.isEmpty { return "no_location" }
            if e.isAllDay { return "all_day" }
            return "virtual_location"
        }()
        switch s.mode {
        case .none:
            return .unavailable(reason: locationReason ?? "travel_mode_none")
        case .fixed:
            return .fixed(minutes: s.fixedMinutes, transport: s.transport)
        case .automatic:
            if let locationReason { return .unavailable(reason: locationReason) }
            guard let dest = e.location?.trimmingCharacters(in: .whitespaces) else { return .unavailable(reason: "no_location") }
            let prior = TravelPlanner.previousEvent(for: e, dayEvents: dayEvents)
            guard let origin = TravelPlanner.origin(for: e, dayEvents: dayEvents, home: home) else {
                return .unavailable(reason: prior != nil ? "already_there" : "no_origin")
            }
            let t = transport ?? s.transport
            if let prior {
                let title = prior.title.trimmingCharacters(in: .whitespaces)
                return .automatic(origin: origin, destination: dest, transport: t, kind: .previousEvent,
                                  label: title.isEmpty ? "previous event" : String(title.prefix(200)))
            }
            return .automatic(origin: origin, destination: dest, transport: t, kind: .home, label: "home")
        }
    }

    // MARK: resolve

    struct Estimate: Equatable {
        let minutes: Int
        let transport: Transport
        let originKind: OriginKind
        let originLabel: String?
        let departBy: Date
        let source: Source
        let cached: Bool
    }

    enum Outcome: Equatable {
        case estimate(Estimate)
        case unavailable(reason: String, detail: String?)
    }

    /// Awaits Apple Maps (bounded by `timeout`) instead of the UI's "not cached yet".
    static func resolve(_ plan: Plan, start: Date, cached: Int?, timeout: TimeInterval, eta: @escaping ETAProvider) async -> Outcome {
        switch plan {
        case let .unavailable(reason):
            return .unavailable(reason: reason, detail: nil)
        case let .fixed(minutes, transport):
            return .estimate(Estimate(minutes: minutes, transport: transport, originKind: .fixed, originLabel: nil,
                                      departBy: start.addingTimeInterval(TimeInterval(-minutes * 60)), source: .fixed, cached: false))
        case let .automatic(origin, destination, transport, kind, label):
            func made(_ m: Int, cached: Bool) -> Outcome {
                .estimate(Estimate(minutes: m, transport: transport, originKind: kind, originLabel: label,
                                   departBy: start.addingTimeInterval(TimeInterval(-m * 60)), source: .appleMaps, cached: cached))
            }
            if let cached { return made(cached, cached: true) }
            do {
                let m = try await withTimeout(timeout) { try await eta(origin, destination, transport, start) }
                return made(max(0, m), cached: false)
            } catch {
                return .unavailable(reason: "eta_error", detail: (error as? TimeoutError)?.errorDescription ?? "Travel estimate unavailable.")
            }
        }
    }

    /// Runs `op`, giving up after `seconds` even if `op` ignores cancellation (MapKit may never call back).
    static func withTimeout<T>(_ seconds: TimeInterval, _ op: @escaping @Sendable () async throws -> T) async throws -> T {
        let once = Once<T>()
        return try await withCheckedThrowingContinuation { c in
            once.set(c)
            once.add(Task {
                do { once.resume(.success(try await op())) } catch { once.resume(.failure(error)) }
            })
            once.add(Task {
                try? await Task.sleep(nanoseconds: UInt64(max(seconds, 0) * 1_000_000_000))
                once.resume(.failure(TimeoutError(seconds: seconds)))
            })
        }
    }

    private final class Once<T>: @unchecked Sendable {
        private let lock = NSLock()
        private var cont: CheckedContinuation<T, Error>?
        private var tasks: [Task<Void, Never>] = []
        private var done = false
        func set(_ c: CheckedContinuation<T, Error>) { lock.lock(); cont = c; lock.unlock() }
        /// Keeps `t` to cancel when the race is decided (at once, if it already is).
        func add(_ t: Task<Void, Never>) {
            lock.lock()
            let late = done
            if !late { tasks.append(t) }
            lock.unlock()
            if late { t.cancel() }
        }
        func resume(_ r: Result<T, Error>) {
            lock.lock()
            let c = cont
            cont = nil
            done = true
            let pending = tasks
            tasks = []
            lock.unlock()
            guard let c else { return }
            c.resume(with: r)
            pending.forEach { $0.cancel() }   // stop the timer (or ask the slow request to stop)
        }
    }

    /// Window form: resolves items in order within one overall time budget; items past it are reported, not awaited.
    static func batch<T>(_ items: [T], budget: TimeInterval = batchBudget, now: () -> Date = Date.init,
                         run: (T, TimeInterval) async -> Outcome) async -> [Outcome] {
        let began = now()
        var out: [Outcome] = []
        for item in items {
            let remaining = min(defaultTimeout, budget - now().timeIntervalSince(began))
            if remaining < 1 {
                out.append(.unavailable(reason: "eta_error", detail: "Skipped: the request's \(Int(budget)) s time budget ran out."))
                continue
            }
            out.append(await run(item, remaining))
        }
        return out
    }

    // MARK: JSON

    /// `{travel: {...}}` or `{travel: null, reason, detail?}`. `iso` formats dates as the rest of the bridge does.
    static func json(_ o: Outcome, iso: (Date) -> String) -> [String: Any] {
        switch o {
        case let .estimate(e):
            return ["travel": [
                "minutes": e.minutes, "transport": e.transport.rawValue, "origin_kind": e.originKind.rawValue,
                "origin_label": e.originLabel ?? NSNull(), "depart_by": iso(e.departBy), "source": e.source.rawValue,
                "cached": e.cached,
            ] as [String: Any]]
        case let .unavailable(reason, detail):
            var d: [String: Any] = ["travel": NSNull(), "reason": reason]
            if let detail { d["detail"] = String(detail.prefix(500)) }
            return d
        }
    }
}
