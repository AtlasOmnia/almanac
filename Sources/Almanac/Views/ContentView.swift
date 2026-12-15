import AppKit
import SwiftUI

struct ContentView: View {
    @Environment(CalendarStore.self) private var store
    @Environment(AppState.self) private var app
    @Environment(\.almanacTheme) private var theme
    @Environment(Preferences.self) private var prefs
    @Environment(Actions.self) private var actions
    @FocusState private var searchFocused: Bool

    var body: some View {
        @Bindable var app = app
        @Bindable var store = store
        NavigationSplitView {
            SidebarView()
                .navigationSplitViewColumnWidth(min: 230, ideal: 260, max: 320)
        } detail: {
            VStack(spacing: 0) {
                if store.isDemo {
                    Text("Demo calendar: sample data only, nothing is saved to your real calendars.")
                        .font(.caption).padding(.vertical, 3).frame(maxWidth: .infinity)
                        .background(Color.orange.opacity(0.2))
                }
                QuickAddBar()
                    .padding(.horizontal, 12)
                    .padding(.vertical, 8)
                Divider()
                if !store.eventAccess {
                    AccessPrompt()
                } else if !app.searchText.trimmingCharacters(in: .whitespaces).isEmpty {
                    SearchResultsView(text: app.searchText.trimmingCharacters(in: .whitespaces))
                } else {
                    switch app.mode {
                    case .day, .week, .days: TimeGridView(days: app.visibleDays)
                    case .month: MonthView()
                    case .year: YearView()
                    case .list: AgendaListView()
                    }
                }
            }
            .background(theme.background)
            .overlay(alignment: .bottom) {
                if let err = store.lastError {
                    HStack {
                        Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.yellow)
                        Text(err).lineLimit(2)
                        Button { store.lastError = nil } label: { Image(systemName: "xmark") }.buttonStyle(.borderless)
                    }
                    .padding(10)
                    .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 10))
                    .padding()
                }
            }
            .inspector(isPresented: $app.showReminders) {
                RemindersPane()
                    .foregroundStyle(theme.textPrimary)
                    .background(theme.surface)
                    .inspectorColumnWidth(min: 220, ideal: 270, max: 360)
            }
        }
        .navigationTitle(app.searchText.isEmpty ? app.title : "Search")
        .searchable(text: $app.searchText, placement: .toolbar, prompt: "Search events")
        .searchFocused($searchFocused)
        .onChange(of: app.searchFocusRequest) { searchFocused = true }
        .toolbar {
            ToolbarItemGroup(placement: .navigation) {
                Button { app.step(-1) } label: { Image(systemName: "chevron.left") }.help("Previous")
                Button("Today") { app.goToday() }
                Button { app.step(1) } label: { Image(systemName: "chevron.right") }.help("Next")
            }
            ToolbarItem(placement: .principal) {
                HStack(spacing: 8) {
                    Picker("View", selection: $app.mode) {
                        ForEach(ViewMode.allCases) { Text($0.rawValue).tag($0) }
                    }
                    .pickerStyle(.segmented)
                    .frame(width: 380)
                    if app.mode == .days { DayCountPicker() }
                }
            }
            ToolbarItemGroup(placement: .primaryAction) {
                if prefs.templates.isEmpty {
                    Button { app.editing = EventDraft(new: .nextHour) } label: { Label("New Event", systemImage: "plus") }
                } else {
                    Menu {
                        Button("New Event") { app.editing = EventDraft(new: .nextHour) }
                        Section("From Template") {
                            ForEach(prefs.templates) { t in Button(t.name) { actions.newEvent(from: t) } }
                        }
                    } label: { Label("New Event", systemImage: "plus") } primaryAction: {
                        app.editing = EventDraft(new: .nextHour)
                    }
                    .help("New event (click) or from a template (hold or arrow)")
                }
                Menu {
                    Button("Find a Time…") { app.showFindTime = true }
                    Button("Share Availability…") { app.showAvailability = true }
                } label: { Label("Scheduling", systemImage: "person.badge.clock") } primaryAction: { app.showFindTime = true }
                .help("Find a time with others (click) or share your availability")
                Button { app.showReminders.toggle() } label: { Label("Reminders", systemImage: "checklist") }
            }
        }
        .sheet(item: $app.editing) { draft in EventEditorView(draft: draft) }
        .sheet(item: $app.inviting) { e in InviteSheet(event: e) }
        .sheet(isPresented: $app.showAvailability) { AvailabilitySheet() }
        .sheet(isPresented: $app.showFindTime) { FindTimeSheet() }
        .sheet(item: $app.editingTemplate) { t in TemplateEditorSheet(template: t) }
    }
}

struct AccessPrompt: View {
    @Environment(CalendarStore.self) private var store

    var body: some View {
        VStack(spacing: 14) {
            Image(systemName: "calendar.badge.exclamationmark").font(.system(size: 48)).foregroundStyle(.secondary)
            Text("Almanac needs access to your calendars").font(.title2.bold())
            Text("It reads the calendars already set up on this Mac (iCloud, Google, Exchange…). Nothing leaves your Mac.")
                .foregroundStyle(.secondary).multilineTextAlignment(.center).frame(maxWidth: 420)
            HStack {
                Button("Grant Access") { Task { await store.requestAccess() } }
                    .buttonStyle(.borderedProminent)
                Button("Open Privacy Settings") {
                    NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Calendars")!)
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

// MARK: - Quick add

struct QuickAddBar: View {
    @Environment(CalendarStore.self) private var store
    @Environment(AppState.self) private var app
    @State private var text = ""
    @State private var message: String?
    @FocusState private var focused: Bool

    private var parsed: ParsedItem? {
        text.trimmingCharacters(in: .whitespaces).isEmpty ? nil : NaturalLanguageParser().parse(text)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 8) {
                Image(systemName: "sparkles").foregroundStyle(.tint)
                TextField("Add anything: “Lunch with Sam Fri 1pm at Joe’s”",
                          text: $text)
                    .textFieldStyle(.plain)
                    .font(.title3)
                    .focused($focused)
                    .onSubmit(submit)
                if !text.isEmpty {
                    Button { text = "" } label: { Image(systemName: "xmark.circle.fill") }
                        .buttonStyle(.plain).foregroundStyle(.secondary)
                }
            }
            .padding(8)
            .background(.quaternary.opacity(0.6), in: RoundedRectangle(cornerRadius: 8))

            if let p = parsed {
                ParsedPreview(item: p)
            } else if let message {
                Text(message).font(.caption).foregroundStyle(.secondary)
            }
        }
        .onChange(of: app.quickAddFocusRequest) { focused = true }
    }

    private func submit() {
        guard let p = parsed else { return }
        do {
            if let d = try store.create(p) { app.selectedDate = d }
            message = "Added \(p.kind == .event ? "event" : "reminder") “\(p.title)”."
            text = ""
        } catch {
            message = "Couldn’t add: \(error.localizedDescription)"
        }
    }
}

struct ParsedPreview: View {
    @Environment(CalendarStore.self) private var store
    let item: ParsedItem

    var body: some View {
        HStack(spacing: 10) {
            chip(item.kind == .event ? "calendar" : "checklist", item.title, bold: true)
            if let s = item.start {
                if item.kind == .event, let e = item.end {
                    chip("clock", Fmt.range(start: s, end: e, allDay: item.isAllDay))
                } else {
                    chip("clock", item.hasTime ? "\(Fmt.day(s)) \(Fmt.time(s))" : Fmt.day(s))
                }
            }
            if let loc = item.location { chip("mappin.and.ellipse", loc) }
            if !item.attendees.isEmpty { chip("person.2", item.attendees.joined(separator: ", ")) }
            if let r = item.recurrence { chip("repeat", r.rawValue.capitalized) }
            if let a = item.alertMinutes { chip("bell", "\(a) min before") }
            if let c = store.calendarName(for: item.calendarHint, kind: item.kind) { chip("tray", c) }
            Spacer(minLength: 0)
            Text("↩︎ to add").font(.caption2).foregroundStyle(.tertiary)
        }
        .font(.caption)
        .lineLimit(1)
    }

    private func chip(_ icon: String, _ text: String, bold: Bool = false) -> some View {
        Label(text, systemImage: icon)
            .fontWeight(bold ? .semibold : .regular)
            .padding(.horizontal, 6).padding(.vertical, 2)
            .background(.quaternary.opacity(0.5), in: Capsule())
    }
}
