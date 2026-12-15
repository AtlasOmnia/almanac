import AppKit
import SwiftUI

// §3 Group scheduling: pick times when everyone is free, hold them as tentative events, confirm one later.

struct FindTimeSheet: View {
    @Environment(CalendarStore.self) private var store
    @Environment(AppState.self) private var app
    @Environment(Preferences.self) private var prefs
    @Environment(Actions.self) private var actions
    @Environment(\.dismiss) private var dismiss
    @State private var title = ""
    @State private var duration = 30
    @State private var dayCount = 5
    @State private var attendees = ""
    @State private var location = ""
    @State private var calendarID: String?
    @State private var chosen: Set<DateInterval> = []
    @State private var touched = false
    @State private var copied = false

    private static let durations = [15, 30, 45, 60, 90, 120]

    private var candidates: [DateInterval] {
        let cal = Calendar.current
        let start = cal.startOfDay(for: max(Date(), app.selectedDate))
        let span = dayCount * 2 + 4
        let end = cal.date(byAdding: .day, value: span, to: start)!
        let days = Array((0..<span).compactMap { cal.date(byAdding: .day, value: $0, to: start) }
            .filter { prefs.includeWeekends || !cal.isDateInWeekend($0) }.prefix(dayCount))
        let mine = store.events(from: start, to: end).filter { !$0.isAllDay && !$0.isFree }
            .map { DateInterval(start: $0.start, end: max($0.start, $0.end)) }
        return GroupScheduling.candidates(people: [PersonBusy(who: "me", busy: mine)], days: days,
                                          startHour: prefs.workdayStartHour, endHour: prefs.workdayEndHour,
                                          durationMinutes: duration, now: Date(), calendar: cal)
    }

    var body: some View {
        let all = candidates
        let suggested = GroupScheduling.suggest(all, calendar: .current)
        let selected = touched ? chosen.intersection(all) : Set(suggested)
        let picked = all.filter { selected.contains($0) }
        let cal = Calendar.current
        let byDay = Dictionary(grouping: all) { cal.startOfDay(for: $0.start) }
        VStack(alignment: .leading, spacing: 12) {
            Text("Find a Time").font(.title2.bold())
            Form {
                TextField("Meeting title", text: $title).accessibilityIdentifier("findtime-title")
                Picker("Length", selection: $duration) {
                    ForEach(Self.durations, id: \.self) { Text(TemplateForm.lengthLabel($0)).tag($0) }
                }
                Stepper("Next \(dayCount) \(prefs.includeWeekends ? "days" : "weekdays")", value: $dayCount, in: 1...14)
                TextField("People (emails, comma-separated)", text: $attendees)
                TextField("Location or call link", text: $location)
                Picker("Calendar for holds", selection: $calendarID) {
                    Text("Default calendar").tag(String?.none)
                    ForEach(store.writableCalendars) { c in Text(c.title).tag(String?.some(c.id)) }
                }
            }
            .formStyle(.grouped)
            .frame(height: 250)
            Text("Free times are from your calendars only, within working hours \(prefs.workdayStartHour):00–\(prefs.workdayEndHour):00. Other people's free/busy can be added by plugins later.")
                .font(.caption).foregroundStyle(.secondary)
            ScrollView {
                VStack(alignment: .leading, spacing: 8) {
                    if all.isEmpty {
                        Text("No common free time in this range. Try more days or a shorter length.").foregroundStyle(.secondary)
                    }
                    ForEach(byDay.keys.sorted(), id: \.self) { day in
                        Text(Agenda.heading(day)).font(.subheadline.bold())
                        FlowRow(items: byDay[day]!) { slot in
                            let on = selected.contains(slot)
                            Button {
                                var s = selected
                                if on { s.remove(slot) } else if s.count < GroupScheduling.maxProposedTimes { s.insert(slot) }
                                chosen = s
                                touched = true
                            } label: {
                                Text(Fmt.time(slot.start)).font(.callout.monospacedDigit()).lineLimit(1).fixedSize()
                                    .padding(.horizontal, 8).padding(.vertical, 3)
                                    .background(on ? Color.accentColor : Color.secondary.opacity(0.15), in: Capsule())
                                    .foregroundStyle(on ? Color.white : Color.primary)
                            }
                            .buttonStyle(.plain)
                            .accessibilityIdentifier("findtime-slot")
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(8)
            }
            .background(.quaternary.opacity(0.4), in: RoundedRectangle(cornerRadius: 6))
            HStack {
                Text("\(picked.count) of \(GroupScheduling.maxProposedTimes) times picked").font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
                Button(copied ? "Copied ✓" : "Copy Times") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(GroupScheduling.proposalText(title: title, times: picked), forType: .string)
                    copied = true
                }
                .disabled(picked.isEmpty)
                Button("Hold \(picked.count) Time\(picked.count == 1 ? "" : "s")") {
                    let p = Proposal(title: title.trimmingCharacters(in: .whitespaces), durationMinutes: duration,
                                     attendees: attendees.split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty },
                                     location: location, calendarID: calendarID)
                    if actions.propose(p, times: picked) != nil { dismiss() }
                }
                .keyboardShortcut(.defaultAction)
                .disabled(picked.isEmpty)
                .help("Adds a tentative “Hold: …” event at each time. Right-click one → Confirm This Time; the others are removed.")
            }
        }
        .padding(20)
        .frame(width: 560, height: 640)
    }
}

/// Simple wrapping row of chips.
struct FlowRow<Item: Hashable, Content: View>: View {
    let items: [Item]
    @ViewBuilder let content: (Item) -> Content

    var body: some View {
        let rows = stride(from: 0, to: items.count, by: 6).map { Array(items[$0..<min($0 + 6, items.count)]) }
        VStack(alignment: .leading, spacing: 6) {
            ForEach(rows, id: \.self) { row in
                HStack(spacing: 6) { ForEach(row, id: \.self) { content($0) } }
            }
        }
    }
}
