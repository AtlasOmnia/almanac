import SwiftUI

// §9 Event templates: editor sheet ("Save as Template…") and Settings → Templates.

/// Form for one template. Used by the sheet and by Settings.
struct TemplateForm: View {
    @Environment(CalendarStore.self) private var store
    @Binding var template: EventTemplate

    private static let durations = [15, 30, 45, 60, 90, 120, 180, 240, 480]
    private static let alerts = [0, 5, 10, 15, 30, 60, 120, 1440]

    var body: some View {
        Section {
            TextField("Template name", text: $template.name).accessibilityIdentifier("template-name")
            TextField("Event title", text: $template.title)
            TextField("Location", text: $template.location)
            Toggle("All-day", isOn: $template.allDay)
            if template.allDay {
                Stepper("\(max(1, template.durationMinutes / 1440)) day\(template.durationMinutes / 1440 == 1 ? "" : "s")",
                        value: Binding(get: { max(1, template.durationMinutes / 1440) },
                                       set: { template.durationMinutes = $0 * 1440 }), in: 1...14)
            } else {
                Picker("Length", selection: $template.durationMinutes) {
                    ForEach(Array(Set(Self.durations + [template.durationMinutes])).sorted(), id: \.self) { m in
                        Text(Self.lengthLabel(m)).tag(m)
                    }
                }
                Toggle("Fixed start time", isOn: Binding(
                    get: { template.startTime != nil },
                    set: { template.startTime = $0 ? (template.startTime ?? "09:00") : nil }))
                if let t = template.startTime.flatMap(EventTemplate.parseTime) {
                    DatePicker("Starts at", selection: Binding(
                        get: { Calendar.current.date(bySettingHour: t.hour, minute: t.minute, second: 0, of: Date())! },
                        set: { d in
                            let c = Calendar.current.dateComponents([.hour, .minute], from: d)
                            template.startTime = String(format: "%02d:%02d", c.hour ?? 9, c.minute ?? 0)
                        }), displayedComponents: .hourAndMinute)
                }
                TimeZonePicker(zoneID: Binding<String?>(get: { template.timeZoneID ?? TimeZone.current.identifier },
                                               set: { template.timeZoneID = $0 == TimeZone.current.identifier ? nil : $0 }))
            }
            Picker("Calendar", selection: $template.calendarKey) {
                Text("Default calendar").tag(String?.none)
                ForEach(store.writableCalendars) { c in Text("\(c.title) (\(c.sourceTitle))").tag(String?.some(c.stableKey)) }
                if let k = template.calendarKey, !store.writableCalendars.contains(where: { $0.stableKey == k }) {
                    Text("\(k) (not on this Mac)").tag(String?.some(k))
                }
            }
            Picker("Alert", selection: $template.alertMinutes) {
                Text("None").tag(Int?.none)
                ForEach(Self.alerts, id: \.self) { m in Text(m == 0 ? "At start" : "\(Self.lengthLabel(m)) before").tag(Int?.some(m)) }
            }
        }
        Section("Notes and link") {
            TextField("Video call or URL", text: $template.url)
            TextField("Notes", text: $template.notes, axis: .vertical).lineLimit(3...6)
        }
    }

    static func lengthLabel(_ m: Int) -> String {
        if m % 1440 == 0 { return "\(m / 1440) day\(m == 1440 ? "" : "s")" }
        if m % 60 == 0 { return "\(m / 60) hr" }
        return m > 60 ? "\(m / 60) hr \(m % 60) min" : "\(m) min"
    }
}

/// Sheet for a new or edited template. Saves into local preferences.
struct TemplateEditorSheet: View {
    @Environment(Preferences.self) private var prefs
    @Environment(\.dismiss) private var dismiss
    @State var template: EventTemplate

    var body: some View {
        let exists = prefs.templates.contains { $0.id == template.id }
        VStack(alignment: .leading, spacing: 12) {
            Text(exists ? "Edit Template" : "New Template").font(.title2.bold())
            Form { TemplateForm(template: $template) }.formStyle(.grouped)
            HStack {
                Spacer()
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Save Template") {
                    var t = template
                    t.sanitize()
                    if let i = prefs.templates.firstIndex(where: { $0.id == t.id }) { prefs.templates[i] = t } else { prefs.templates.append(t) }
                    dismiss()
                }
                .keyboardShortcut(.defaultAction)
                .disabled(template.title.trimmingCharacters(in: .whitespaces).isEmpty)
            }
        }
        .padding(20)
        .frame(width: 460, height: 560)
    }
}

struct TemplatesSettings: View {
    @Environment(Preferences.self) private var prefs
    @State private var selection: UUID?

    var body: some View {
        @Bindable var prefs = prefs
        HStack(spacing: 0) {
            VStack(spacing: 0) {
                List(selection: $selection) {
                    ForEach(prefs.templates) { Text($0.name).tag($0.id) }
                        .onMove { prefs.templates.move(fromOffsets: $0, toOffset: $1) }
                }
                HStack {
                    Button {
                        let t = EventTemplate(name: "New Template", title: "")
                        prefs.templates.append(t)
                        selection = t.id
                    } label: { Image(systemName: "plus") }
                    Button {
                        prefs.templates.removeAll { $0.id == selection }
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
            if let idx = prefs.templates.firstIndex(where: { $0.id == selection }) {
                Form { TemplateForm(template: $prefs.templates[idx]) }.formStyle(.grouped)
            } else {
                Text("Templates prefill new events: title, length, place, calendar, alert, notes. Make one here or right-click an event → Save as Template…, then use the + menu → From Template. Templates stay on this Mac.")
                    .foregroundStyle(.secondary).multilineTextAlignment(.center).padding()
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
    }
}
