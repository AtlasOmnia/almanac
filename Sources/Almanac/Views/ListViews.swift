import AppKit
import SwiftUI

// MARK: - List view (agenda)

/// Upcoming events and dated reminders grouped by day, starting at the selected date.
struct AgendaListView: View {
    @Environment(CalendarStore.self) private var store
    @Environment(AppState.self) private var app
    @Environment(\.almanacTheme) private var theme

    var body: some View {
        let cal = Calendar.current
        let start = cal.startOfDay(for: app.selectedDate)
        let end = cal.date(byAdding: .day, value: app.listSpan, to: start)!
        let reminders = app.remindersOnCalendar ? store.reminders.filter { $0.due != nil } : []
        let days = Agenda.days(events: store.events(from: start, to: end), reminders: reminders,
                               from: start, span: app.listSpan)
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 0, pinnedViews: [.sectionHeaders]) {
                if days.isEmpty {
                    Text("Nothing scheduled in the next \(app.listSpan) days.")
                        .foregroundStyle(theme.textSecondary).padding(24)
                        .accessibilityIdentifier("list-empty")
                }
                ForEach(days) { d in
                    Section {
                        ForEach(d.events) { e in AgendaEventRow(event: e, day: d.day) }
                        ForEach(d.reminders) { r in AgendaReminderRow(reminder: r) }
                    } header: {
                        AgendaHeader(day: d.day)
                    }
                }
                if app.listSpan < Agenda.maxSpan {
                    Button("Show \(min(Agenda.defaultSpan, Agenda.maxSpan - app.listSpan)) more days") {
                        app.listSpan = min(Agenda.maxSpan, app.listSpan + Agenda.defaultSpan)
                    }
                    .buttonStyle(.link).padding(16)
                }
            }
            .frame(maxWidth: 760, alignment: .leading)
            .frame(maxWidth: .infinity)
        }
        .background(theme.background)
        .fontDesign(theme.fontDesign)
        .accessibilityIdentifier("agenda-list")
    }
}

struct AgendaHeader: View {
    @Environment(\.almanacTheme) private var theme
    let day: Date
    var body: some View {
        let today = Calendar.current.isDateInToday(day)
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Text(Agenda.heading(day)).font(.headline).foregroundStyle(today ? theme.accentColor : theme.textPrimary)
            if Agenda.heading(day) != day.formatted(.dateTime.weekday(.wide).month(.wide).day()) {
                Text(day.formatted(.dateTime.weekday(.wide).month(.wide).day()))
                    .font(.subheadline).foregroundStyle(theme.textSecondary)
            }
            Spacer()
        }
        .padding(.horizontal, 16).padding(.top, 14).padding(.bottom, 6)
        .background(theme.background.opacity(0.97))
    }
}

/// One event row: time, calendar colour, title, location and calendar. Click for details;
/// double-click opens the day.
struct AgendaEventRow: View {
    @Environment(CalendarStore.self) private var store
    @Environment(AppState.self) private var app
    @Environment(\.almanacTheme) private var theme
    let event: CalEvent
    let day: Date
    var showDate = false

    var body: some View {
        let cal = store.calendarInfo(event.calendarID)
        HStack(alignment: .firstTextBaseline, spacing: 10) {
            VStack(alignment: .trailing, spacing: 1) {
                if showDate {
                    Text(event.start.formatted(.dateTime.month(.abbreviated).day().year()))
                        .font(.caption.weight(.semibold)).foregroundStyle(theme.textPrimary)
                }
                Text(showDate ? (event.isAllDay ? "All day" : Fmt.time(event.start)) : Agenda.timeLabel(event, on: day))
                    .font(.callout.monospacedDigit()).foregroundStyle(theme.textSecondary)
                if !event.isAllDay, !showDate, event.start >= Calendar.current.startOfDay(for: day) {
                    Text(Fmt.time(event.end)).font(.caption.monospacedDigit()).foregroundStyle(theme.textSecondary.opacity(0.7))
                }
            }
            .frame(width: showDate ? 104 : 72, alignment: .trailing)
            RoundedRectangle(cornerRadius: 2).fill(store.color(for: event.calendarID)).frame(width: 4, height: 30)
                .alignmentGuide(.firstTextBaseline) { $0[VerticalAlignment.center] }
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(event.title.isEmpty ? "Untitled" : event.title)
                        .font(.body.weight(theme.titleWeight)).foregroundStyle(theme.textPrimary).lineLimit(1)
                    if event.isRecurring { Image(systemName: "repeat").font(.caption2).foregroundStyle(theme.textSecondary) }
                    if event.conference != nil { Image(systemName: "video").font(.caption2).foregroundStyle(theme.textSecondary) }
                    if !event.isAllDay, EventTimeZone.needsLabel(eventZone: event.timeZoneID, viewer: .current, at: event.start),
                       let tz = event.timeZoneID.flatMap(TimeZone.init(identifier:)) {
                        Text(EventTimeZone.range(start: event.start, end: event.end, zone: tz))
                            .font(.caption2).foregroundStyle(theme.textSecondary)
                            .padding(.horizontal, 4).background(theme.surfaceAlt, in: Capsule())
                    }
                    if !event.editable { Image(systemName: "lock").font(.caption2).foregroundStyle(theme.textSecondary).help("Read-only calendar") }
                }
                HStack(spacing: 10) {
                    if let l = event.location, !l.isEmpty {
                        Label(l, systemImage: "mappin.and.ellipse").lineLimit(1)
                    }
                    Text(cal?.title ?? "")
                }
                .font(.caption).foregroundStyle(theme.textSecondary)
            }
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 16).padding(.vertical, 6)
        .contentShape(Rectangle())
        .onTapGesture(count: 2) { app.reveal(event) }
        .eventInteractions(event)
        .accessibilityElement(children: .combine)
        .accessibilityIdentifier("agenda-event")
    }
}

struct AgendaReminderRow: View {
    @Environment(CalendarStore.self) private var store
    @Environment(\.almanacTheme) private var theme
    let reminder: ReminderItem
    @State private var completing = false

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 10) {
            Text(reminder.dueHasTime ? reminder.due.map { Fmt.time($0) } ?? "" : "")
                .font(.callout.monospacedDigit()).foregroundStyle(theme.textSecondary)
                .frame(width: 72, alignment: .trailing)
            Button {
                withAnimation(.easeOut(duration: 0.25)) { completing = true }
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { store.complete(reminder) }
            } label: {
                Image(systemName: completing ? "checkmark.circle.fill" : "circle").foregroundStyle(store.color(for: reminder.listID))
            }
            .buttonStyle(.plain).frame(width: 14).help("Mark as completed")
            Text(reminder.title).foregroundStyle(theme.textPrimary).strikethrough(completing).lineLimit(1)
                .padding(.leading, 4)
            Text(store.calendarInfo(reminder.listID)?.title ?? "").font(.caption).foregroundStyle(theme.textSecondary)
            Spacer(minLength: 0)
        }
        .opacity(completing ? 0.4 : 1)
        .padding(.horizontal, 16).padding(.vertical, 6)
        .accessibilityIdentifier("agenda-reminder")
    }
}

// MARK: - Search

/// Results for the toolbar search field: events a year back and two years ahead, upcoming first,
/// then reminders. Shown in place of the calendar while the field has text.
struct SearchResultsView: View {
    @Environment(CalendarStore.self) private var store
    @Environment(AppState.self) private var app
    @Environment(\.almanacTheme) private var theme
    let text: String
    @State private var results: [CalEvent] = []
    @State private var reminders: [ReminderItem] = []
    @State private var searched = ""

    var body: some View {
        let now = Date()
        let upcoming = results.filter { $0.end > now }
        let past = results.filter { $0.end <= now }
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 0, pinnedViews: [.sectionHeaders]) {
                if searched == text, results.isEmpty, reminders.isEmpty {
                    VStack(alignment: .leading, spacing: 4) {
                        Text("No results for “\(text)”").font(.headline)
                        Text("Searches titles, places, notes, people and calendar names, a year back and two years ahead. Use \"quotes\" for an exact phrase.")
                            .font(.callout).foregroundStyle(theme.textSecondary)
                    }
                    .padding(24).accessibilityIdentifier("search-empty")
                }
                section("Upcoming", upcoming)
                section("Past", past)
                if !reminders.isEmpty {
                    Section {
                        ForEach(reminders) { AgendaReminderRow(reminder: $0) }
                    } header: { header("Reminders", reminders.count) }
                }
            }
            .frame(maxWidth: 760, alignment: .leading)
            .frame(maxWidth: .infinity)
        }
        .background(theme.background)
        .fontDesign(theme.fontDesign)
        .accessibilityIdentifier("search-results")
        .task(id: "\(text)|\(store.revision)") {
            if searched != "" { try? await Task.sleep(for: .milliseconds(180)) }   // debounce typing
            guard !Task.isCancelled else { return }
            run(now: now)
        }
    }

    @ViewBuilder private func section(_ title: String, _ events: [CalEvent]) -> some View {
        if !events.isEmpty {
            Section {
                ForEach(events.prefix(300)) { e in AgendaEventRow(event: e, day: e.start, showDate: true) }
                if events.count > 300 { Text("Showing the first 300. Add words to narrow it down.").font(.caption).padding(16) }
            } header: { header(title, events.count) }
        }
    }

    private func header(_ title: String, _ n: Int) -> some View {
        HStack {
            Text(title).font(.headline).foregroundStyle(theme.textPrimary)
            Text("\(n)").font(.subheadline).foregroundStyle(theme.textSecondary)
            Spacer()
        }
        .padding(.horizontal, 16).padding(.top, 14).padding(.bottom, 6)
        .background(theme.background.opacity(0.97))
    }

    private func run(now: Date) {
        let q = SearchQuery(text)
        guard !q.isEmpty else { results = []; reminders = []; searched = text; return }
        let range = SearchWindow.range(around: now)
        let found = store.events(from: range.start, to: range.end)
            .filter { q.matches($0, calendarTitle: store.calendarInfo($0.calendarID)?.title ?? "") }
        results = SearchWindow.order(found, now: now)
        reminders = store.reminders.filter { q.matches($0, listTitle: store.calendarInfo($0.listID)?.title ?? "") }
        searched = text
    }
}
