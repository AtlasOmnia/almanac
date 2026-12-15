import AppKit
import SwiftUI

// MARK: - Reminders

struct RemindersPane: View {
    @Environment(CalendarStore.self) private var store
    @Environment(\.almanacTheme) private var theme
    @State private var newText = ""
    @State private var error: String?

    var body: some View {
        let cal = Calendar.current
        let startToday = cal.startOfDay(for: Date())
        let tomorrow = cal.date(byAdding: .day, value: 1, to: startToday)!
        let rs = store.reminders
        let overdue = rs.filter { ($0.due ?? .distantFuture) < startToday }
        let today = rs.filter { guard let d = $0.due else { return false }; return d >= startToday && d < tomorrow }
        let later = rs.filter { $0.due != nil && $0.due! >= tomorrow }
        let undated = rs.filter { $0.due == nil }

        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("Reminders").font(.headline)
                Spacer()
                Text("\(rs.count)").foregroundStyle(.secondary)
            }
            TextField("New reminder — “Pay rent Friday 9am”", text: $newText)
                .textFieldStyle(.roundedBorder)
                .onSubmit(add)
            if let error { Text(error).font(.caption).foregroundStyle(.red) }

            if !store.reminderAccess {
                Text("Allow Reminders access to see your to-dos here.").font(.caption).foregroundStyle(.secondary)
                Button("Grant Access") { Task { await store.requestAccess() } }
                Spacer()
            } else {
                List {
                    section("Overdue", overdue, tint: .red)
                    section("Today", today, tint: theme.accentColor)
                    section("Upcoming", later, tint: .secondary)
                    section("No Date", undated, tint: .secondary)
                }
                .listStyle(.inset)
                .scrollContentBackground(.hidden)
                .overlay {
                    if rs.isEmpty { Text("All done 🎉").foregroundStyle(.secondary) }
                }
            }
        }
        .padding(10)
        .smokeOpaque()
    }

    @ViewBuilder
    private func section(_ title: String, _ items: [ReminderItem], tint: Color) -> some View {
        if !items.isEmpty {
            Section {
                ForEach(items) { r in ReminderRow(reminder: r, overdue: title == "Overdue") }
            } header: {
                Text(title).foregroundStyle(tint)
            }
        }
    }

    private func add() {
        guard !newText.trimmingCharacters(in: .whitespaces).isEmpty else { return }
        do {
            try store.create(NaturalLanguageParser().parse(newText, as: .reminder))
            newText = ""
            error = nil
        } catch {
            self.error = error.localizedDescription
        }
    }
}

struct ReminderRow: View {
    @Environment(CalendarStore.self) private var store
    let reminder: ReminderItem
    let overdue: Bool

    var body: some View {
        HStack(alignment: .top, spacing: 8) {
            Button { store.complete(reminder) } label: {
                Image(systemName: "circle").foregroundStyle(Color(hex: reminder.colorHex))
            }
            .buttonStyle(.plain)
            .help("Mark complete")
            VStack(alignment: .leading, spacing: 1) {
                Text(reminder.title).lineLimit(2)
                if let d = reminder.due {
                    Text(reminder.dueHasTime ? "\(Fmt.day(d)) \(Fmt.time(d))" : Fmt.day(d))
                        .font(.caption).foregroundStyle(overdue ? .red : .secondary)
                }
            }
        }
    }
}

// MARK: - Menu bar

struct MenuBarView: View {
    @Environment(CalendarStore.self) private var store
    @Environment(AppState.self) private var app
    @Environment(TravelService.self) private var travel
    @Environment(\.openWindow) private var openWindow
    @State private var month = Date()
    @State private var text = ""
    @State private var message: String?

    var body: some View {
        let cal = Calendar.current
        let grid = cal.monthGrid(for: month)
        let busy = store.busyDays(from: grid.first!, to: cal.date(byAdding: .day, value: 1, to: grid.last!)!)
        let startDay = cal.startOfDay(for: app.selectedDate)
        let days = (0..<5).compactMap { cal.date(byAdding: .day, value: $0, to: startDay) }
        let events = store.events(from: startDay, to: cal.date(byAdding: .day, value: 5, to: startDay)!)

        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Button { month = cal.date(byAdding: .month, value: -1, to: month)! } label: { Image(systemName: "chevron.left") }
                    .buttonStyle(.borderless)
                Spacer()
                Text(month.formatted(.dateTime.month(.wide).year())).font(.headline)
                Spacer()
                Button { month = cal.date(byAdding: .month, value: 1, to: month)! } label: { Image(systemName: "chevron.right") }
                    .buttonStyle(.borderless)
            }
            MiniMonthView(month: month, selected: app.selectedDate, busyDays: busy) { app.selectedDate = $0 }

            TextField("Quick add…", text: $text)
                .textFieldStyle(.roundedBorder)
                .onSubmit {
                    let p = NaturalLanguageParser().parse(text)
                    do {
                        if let d = try store.create(p) { app.selectedDate = d }
                        message = "Added “\(p.title)”"
                        text = ""
                    } catch { message = error.localizedDescription }
                }
            if let message { Text(message).font(.caption).foregroundStyle(.secondary) }

            Divider()
            ScrollView {
                VStack(alignment: .leading, spacing: 8) {
                    ForEach(days, id: \.self) { day in
                        let next = cal.date(byAdding: .day, value: 1, to: day)!
                        let dayEvents = events.filter { $0.overlaps(day, next) }
                        if !dayEvents.isEmpty {
                            Text(cal.isDateInToday(day) ? "Today" : cal.isDateInTomorrow(day) ? "Tomorrow" : Fmt.day(day))
                                .font(.caption.bold()).foregroundStyle(.secondary)
                            ForEach(dayEvents) { e in
                                HStack(spacing: 6) {
                                    RoundedRectangle(cornerRadius: 1.5).fill(store.color(for: e.calendarID)).frame(width: 3, height: 16)
                                    Text(e.title).lineLimit(1)
                                    Spacer()
                                    if let t = travel.estimate(for: e, dayEvents: dayEvents) {
                                        Image(systemName: t.transport.symbol).foregroundStyle(.orange)
                                            .help("Leave by \(Fmt.time(TravelPlanner.leaveBy(e, minutes: t.minutes)))")
                                    }
                                    if let link = e.conference {
                                        Button { NSWorkspace.shared.open(link.url) } label: { Image(systemName: "video.fill") }
                                            .buttonStyle(.borderless).help("Join \(link.service)")
                                    }
                                    Text(e.isAllDay ? "all-day" : Fmt.time(e.start)).font(.caption).foregroundStyle(.secondary)
                                }
                                .font(.callout)
                            }
                        }
                    }
                    if events.isEmpty { Text("No events").font(.caption).foregroundStyle(.secondary) }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .frame(maxHeight: 240)

            Divider()
            HStack {
                Button("Open Almanac") {
                    openWindow(id: "main")
                    NSApp.activate()
                }
                Spacer()
                Button("Quit") { NSApp.terminate(nil) }
            }
        }
        .padding(12)
        .frame(width: 320)
        .onAppear { month = app.selectedDate }
    }
}

// MARK: - Availability

struct AvailabilitySheet: View {
    @Environment(CalendarStore.self) private var store
    @Environment(AppState.self) private var app
    @Environment(Preferences.self) private var prefs
    @Environment(\.dismiss) private var dismiss
    @State private var dayCount = 5
    @State private var copied = false

    var body: some View {
        let cal = Calendar.current
        let start = cal.startOfDay(for: max(Date(), app.selectedDate))
        let span = dayCount * 2 + 4
        let end = cal.date(byAdding: .day, value: span, to: start)!
        let candidates = (0..<span).compactMap { cal.date(byAdding: .day, value: $0, to: start) }
        let days = Array(candidates.filter { prefs.includeWeekends || !cal.isDateInWeekend($0) }.prefix(dayCount))
        let busy = store.events(from: start, to: end)
            .filter { !$0.isAllDay && !$0.isFree }
            .map { DateInterval(start: $0.start, end: max($0.start, $0.end)) }
        let slots = Availability.freeSlots(busy: busy, days: days, startHour: prefs.workdayStartHour,
                                           endHour: prefs.workdayEndHour, minimumMinutes: prefs.minimumSlotMinutes,
                                           now: Date(), calendar: cal)
        let text = "Here’s when I’m free (\(TimeZone.current.abbreviation() ?? TimeZone.current.identifier)):\n"
            + Availability.format(slots, calendar: cal)

        VStack(alignment: .leading, spacing: 12) {
            Text("Share Availability").font(.title2.bold())
            Stepper("Next \(dayCount) \(prefs.includeWeekends ? "days" : "weekdays")", value: $dayCount, in: 1...14)
            Text("Working hours \(prefs.workdayStartHour):00–\(prefs.workdayEndHour):00, slots of at least \(prefs.minimumSlotMinutes) min. Change these in Settings.")
                .font(.caption).foregroundStyle(.secondary)
            ScrollView {
                Text(text).textSelection(.enabled).frame(maxWidth: .infinity, alignment: .leading).padding(8)
            }
            .background(.quaternary.opacity(0.4), in: RoundedRectangle(cornerRadius: 6))
            HStack {
                Spacer()
                Button("Done") { dismiss() }.keyboardShortcut(.cancelAction)
                Button(copied ? "Copied ✓" : "Copy") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(text, forType: .string)
                    copied = true
                }
                .keyboardShortcut(.defaultAction)
            }
        }
        .padding(20)
        .frame(width: 480, height: 440)
    }
}

// MARK: - Settings

struct SettingsView: View {
    var body: some View {
        TabView {
            GeneralSettings().tabItem { Label("General", systemImage: "gearshape") }
            AppearanceSettings().tabItem { Label("Appearance", systemImage: "paintpalette") }
            TravelSettings().tabItem { Label("Travel", systemImage: "car") }
            InvitationSettings().tabItem { Label("Invitations", systemImage: "envelope") }
            WeatherSettings().tabItem { Label("Weather", systemImage: "cloud.sun") }
            CalendarSetsSettings().tabItem { Label("Calendar Sets", systemImage: "square.stack.3d.up") }
            TemplatesSettings().tabItem { Label("Templates", systemImage: "doc.on.doc") }
        }
        .frame(width: 600, height: 480)
    }
}

struct GeneralSettings: View {
    @Environment(Preferences.self) private var prefs
    @Environment(AppState.self) private var app

    var body: some View {
        @Bindable var prefs = prefs
        @Bindable var app = app
        Form {
            Section("Calendar") {
                Toggle("Show reminders on the calendar", isOn: $app.remindersOnCalendar)
                Picker("Days view shows", selection: $app.dayCount) {
                    ForEach(Array(DaySpan.range), id: \.self) { Text($0 == 1 ? "1 day" : "\($0) days").tag($0) }
                }
                Text("Both settings apply to this Mac only.").font(.caption).foregroundStyle(.secondary)
            }
            Section("Time zones") {
                Picker("Second time zone", selection: $prefs.secondaryTimeZoneID) {
                    Text("None").tag("")
                    ForEach(TimeZone.knownTimeZoneIdentifiers, id: \.self) { Text($0.replacingOccurrences(of: "_", with: " ")).tag($0) }
                }
                Text("Shown beside the hour labels and in event details.").font(.caption).foregroundStyle(.secondary)
            }
            Section("Availability") {
                Stepper("Workday starts at \(prefs.workdayStartHour):00", value: $prefs.workdayStartHour, in: 0...22)
                Stepper("Workday ends at \(prefs.workdayEndHour):00", value: $prefs.workdayEndHour, in: (prefs.workdayStartHour + 1)...24)
                Stepper("Minimum free slot: \(prefs.minimumSlotMinutes) min", value: $prefs.minimumSlotMinutes, in: 15...240, step: 15)
                Toggle("Include weekends", isOn: $prefs.includeWeekends)
            }
        }
        .formStyle(.grouped)
    }
}

struct TravelSettings: View {
    @Environment(Preferences.self) private var prefs
    @State private var home = ""

    var body: some View {
        @Bindable var prefs = prefs
        Form {
            Section {
                HStack {
                    TextField("Home address", text: $home, prompt: Text("e.g. 1 Main St, Springfield"))
                        .onSubmit { prefs.homeAddress = home }
                    Button("Set") { prefs.homeAddress = home }
                }
                Picker("Usually travel by", selection: $prefs.defaultTransport) {
                    ForEach(Transport.allCases) { Label($0.label, systemImage: $0.symbol).tag($0) }
                }
                Toggle("Automatic travel time for every event with a location", isOn: $prefs.autoTravelForLocations)
                Stepper("“Time to leave” buffer: \(prefs.leaveBufferMinutes) min", value: $prefs.leaveBufferMinutes, in: 0...60, step: 5)
            } footer: {
                Text("Automatic estimates use Apple Maps from your previous event’s location, or from home for the first trip of the day. Video calls and online events are skipped. Per-event settings are in the event editor.")
                    .font(.caption).foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
        .onAppear { home = prefs.homeAddress }
    }
}

struct InvitationSettings: View {
    @Environment(Preferences.self) private var prefs

    var body: some View {
        @Bindable var prefs = prefs
        Form {
            Section {
                TextField("Your name", text: $prefs.myName)
                TextField("Your email", text: $prefs.myEmail)
            } footer: {
                Text("Used as the organizer on invitations you send. Invitations open in your default email app.")
                    .font(.caption).foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
    }
}

struct WeatherSettings: View {
    @Environment(Preferences.self) private var prefs
    @Environment(WeatherService.self) private var weather
    @State private var city = ""

    var body: some View {
        @Bindable var prefs = prefs
        Form {
            Section {
                HStack {
                    TextField("City", text: $city, prompt: Text("e.g. Boston"))
                        .onSubmit { prefs.weatherCity = city }
                    Button("Set") { prefs.weatherCity = city }
                }
                Toggle("Fahrenheit", isOn: $prefs.useFahrenheit)
                if let name = weather.locationName { Text("Showing forecast for \(name)").font(.caption) }
                if let status = weather.status { Text(status).font(.caption).foregroundStyle(.red) }
            } footer: {
                Text("16-day forecasts from Open-Meteo (free, no account). Leave the city empty to turn weather off.")
                    .font(.caption).foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
        .onAppear { city = prefs.weatherCity }
    }
}

struct CalendarSetsSettings: View {
    @Environment(Preferences.self) private var prefs
    @Environment(CalendarStore.self) private var store
    @State private var selection: UUID?

    var body: some View {
        @Bindable var prefs = prefs
        HStack(spacing: 0) {
            VStack(spacing: 0) {
                List(selection: $selection) {
                    ForEach(prefs.calendarSets) { Text($0.name).tag($0.id) }
                }
                HStack {
                    Button {
                        let set = CalendarSet(name: "New Set", calendarKeys: Set(store.calendars.map(\.stableKey)))
                        prefs.calendarSets.append(set)
                        selection = set.id
                    } label: { Image(systemName: "plus") }
                    Button {
                        prefs.calendarSets.removeAll { $0.id == selection }
                        if prefs.activeSetID == selection { prefs.activeSetID = nil }
                        selection = nil
                    } label: { Image(systemName: "minus") }
                    .disabled(selection == nil)
                    Spacer()
                }
                .buttonStyle(.borderless)
                .padding(6)
            }
            .frame(width: 180)
            Divider()
            if let idx = prefs.calendarSets.firstIndex(where: { $0.id == selection }) {
                Form {
                    TextField("Name", text: $prefs.calendarSets[idx].name)
                    Section("Calendars in this set") {
                        ForEach(store.calendars) { c in
                            Toggle(isOn: Binding(
                                get: { prefs.calendarSets[idx].calendarKeys.contains(c.stableKey) },
                                set: { on in
                                    if on { prefs.calendarSets[idx].calendarKeys.insert(c.stableKey) }
                                    else { prefs.calendarSets[idx].calendarKeys.remove(c.stableKey) }
                                })) {
                                HStack {
                                    Circle().fill(Color(hex: c.colorHex)).frame(width: 8, height: 8)
                                    Text(c.title)
                                    Text(c.sourceTitle).foregroundStyle(.secondary).font(.caption)
                                }
                            }
                        }
                    }
                }
                .formStyle(.grouped)
            } else {
                Text("Create a set such as “Work” or “Personal”, then switch between them from the sidebar.")
                    .foregroundStyle(.secondary).multilineTextAlignment(.center).padding()
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
    }
}
