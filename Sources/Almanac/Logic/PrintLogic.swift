import Foundation

// §10 Printing (DEVELOPMENT.md). Platform-neutral: what to print and how it splits into pages.

enum PrintLayout: Equatable { case agenda, month }

struct PrintPlan: Equatable {
    var layout: PrintLayout
    var start: Date
    var end: Date          // exclusive
    var title: String

    /// What the current view prints: Month → that month's grid; Year → the year as a 365-day agenda is useless,
    /// so it prints the selected month; Day/Week/Days/List → an agenda of the visible days.
    static func make(mode: ViewMode, selected: Date, visibleDays: [Date], listSpan: Int, calendar: Calendar = .current) -> PrintPlan {
        switch mode {
        case .month, .year:
            let m = calendar.dateInterval(of: .month, for: selected)!
            return PrintPlan(layout: .month, start: m.start, end: m.end,
                             title: selected.formatted(Date.FormatStyle(timeZone: calendar.timeZone).month(.wide).year()))
        case .list:
            let s = calendar.startOfDay(for: selected)
            let e = calendar.date(byAdding: .day, value: max(1, listSpan), to: s)!
            return PrintPlan(layout: .agenda, start: s, end: e, title: rangeTitle(s, e, calendar))
        case .day, .week, .days:
            let s = calendar.startOfDay(for: visibleDays.first ?? selected)
            let e = calendar.date(byAdding: .day, value: 1, to: calendar.startOfDay(for: visibleDays.last ?? selected))!
            return PrintPlan(layout: .agenda, start: s, end: e, title: rangeTitle(s, e, calendar))
        }
    }

    static func rangeTitle(_ s: Date, _ e: Date, _ calendar: Calendar) -> String {
        let last = calendar.date(byAdding: .day, value: -1, to: e)!
        let f = Date.FormatStyle(timeZone: calendar.timeZone)
        if calendar.isDate(s, inSameDayAs: last) { return s.formatted(f.weekday(.wide).month(.wide).day().year()) }
        return "\(s.formatted(f.month(.abbreviated).day())) – \(last.formatted(f.month(.abbreviated).day().year()))"
    }
}

/// A printed agenda page: whole days, or one day split across pages ("continued").
struct PrintPage: Equatable {
    struct Block: Equatable {
        var day: Date
        var continued: Bool
        var events: [CalEvent]
        var reminders: [ReminderItem]
    }
    var blocks: [Block]
}

enum PrintPagination {
    /// Lines per printed agenda page (US Letter / A4 portrait at 10–11 pt with margins).
    static let linesPerPage = 46

    /// Splits days into pages. A day header costs 2 lines, each event/reminder 1 (2 with a location).
    /// Days never start in the last 3 lines of a page; long days continue on the next page with a repeated header.
    static func pages(_ days: [AgendaDay], linesPerPage: Int = linesPerPage) -> [PrintPage] {
        var pages: [PrintPage] = []
        var current: [PrintPage.Block] = []
        var used = 0
        func flush() { if !current.isEmpty { pages.append(PrintPage(blocks: current)); current = []; used = 0 } }
        for d in days {
            var items: [(event: CalEvent?, reminder: ReminderItem?, cost: Int)] =
                d.events.map { ($0, nil, ($0.location ?? "").isEmpty ? 1 : 2) } + d.reminders.map { (nil, $0, 1) }
            var continued = false
            while !items.isEmpty {
                if used + 2 + min(items[0].cost, 3) > linesPerPage { flush() }
                used += 2
                var block = PrintPage.Block(day: d.day, continued: continued, events: [], reminders: [])
                while let first = items.first, used + first.cost <= linesPerPage || (block.events.isEmpty && block.reminders.isEmpty) {
                    if let e = first.event { block.events.append(e) }
                    if let r = first.reminder { block.reminders.append(r) }
                    used += first.cost
                    items.removeFirst()
                }
                current.append(block)
                if !items.isEmpty { flush(); continued = true }
            }
        }
        flush()
        return pages.isEmpty ? [PrintPage(blocks: [])] : pages
    }
}
