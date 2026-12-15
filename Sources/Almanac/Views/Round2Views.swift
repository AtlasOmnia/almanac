import AppKit
import SwiftUI
import UniformTypeIdentifiers

// MARK: - Reminders on the calendar (DEVELOPMENT.md §2)

/// A reminder shown in the grid, all-day row or a month cell: checkbox completes it in place,
/// clicking the chip opens its details.
struct ReminderChip: View {
    @Environment(CalendarStore.self) private var store
    @Environment(\.almanacTheme) private var theme
    let placed: PlacedReminder
    @State private var completing = false
    @State private var showDetail = false

    var body: some View {
        let r = placed.reminder
        let color = store.color(for: r.listID)
        HStack(alignment: .firstTextBaseline, spacing: 4) {
            Button(action: complete) {
                Image(systemName: completing ? "checkmark.circle.fill" : "circle")
                    .font(.system(size: max(theme.metrics.eventTitleSize - 0.5, 9)))
                    .foregroundStyle(color)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .help("Mark as completed")
            .accessibilityLabel("Complete \(r.title)")
            Text(r.title)
                .font(theme.detailFont.weight(theme.titleWeight))
                .foregroundStyle(placed.overdue ? theme.nowLine : theme.textPrimary)
                .strikethrough(completing)
                .lineLimit(1)
            if placed.overdue {
                Text("overdue").font(theme.detailFont).foregroundStyle(theme.textSecondary).lineLimit(1)
            } else if case .timed = placed.slot, let due = r.due {
                Text(Fmt.time(due)).font(theme.detailFont).foregroundStyle(theme.textSecondary).lineLimit(1)
            }
            Spacer(minLength: 0)
        }
        .padding(.leading, 6).padding(.trailing, 3).padding(.vertical, 1)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background(theme.surface.opacity(0.92), in: RoundedRectangle(cornerRadius: 4))
        .overlay(alignment: .leading) { Rectangle().fill(color).frame(width: 3) }
        .clipShape(RoundedRectangle(cornerRadius: 4))
        .overlay(RoundedRectangle(cornerRadius: 4).strokeBorder(color.opacity(0.45), lineWidth: 0.5))
        .opacity(completing ? 0.35 : 1)
        .contentShape(Rectangle())
        .onTapGesture { showDetail = true }
        .popover(isPresented: $showDetail, arrowEdge: .trailing) {
            ReminderDetailView(reminder: r, overdue: placed.overdue) { showDetail = false }
        }
        .help("Reminder: \(r.title)")
    }

    private func complete() {
        withAnimation(.easeOut(duration: 0.25)) { completing = true }
        let r = placed.reminder
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { store.complete(r) }
    }
}

struct ReminderDetailView: View {
    @Environment(CalendarStore.self) private var store
    let reminder: ReminderItem
    var overdue = false
    var dismiss: () -> Void = {}

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(alignment: .firstTextBaseline) {
                Image(systemName: "checklist").foregroundStyle(store.color(for: reminder.listID))
                Text(reminder.title.isEmpty ? "Untitled" : reminder.title).font(.title3.bold()).textSelection(.enabled)
            }
            if let due = reminder.due {
                Label(reminder.dueHasTime ? "\(Fmt.day(due)) \(Fmt.time(due))" : Fmt.day(due), systemImage: "clock")
                    .foregroundStyle(overdue ? Color.red : Color.primary)
                if overdue { Text("Overdue").font(.caption).foregroundStyle(.red) }
            }
            Label(store.calendarInfo(reminder.listID)?.title ?? "Reminders", systemImage: "list.bullet")
                .foregroundStyle(.secondary)
            if let notes = reminder.notes, !notes.isEmpty {
                ScrollView { Text(notes).font(.callout).textSelection(.enabled).frame(maxWidth: .infinity, alignment: .leading) }
                    .frame(maxHeight: 120)
            }
            Divider()
            HStack {
                Button("Complete") { dismiss(); store.complete(reminder) }.keyboardShortcut(.defaultAction)
                Spacer()
                Button("Delete", role: .destructive) { dismiss(); store.deleteReminder(reminder) }
            }
        }
        .padding(16)
        .frame(width: 300)
    }
}

// MARK: - Attachments (DEVELOPMENT.md §4)

/// Files attached to a saved event (detail popover and editor). Drop files onto it to attach them.
struct AttachmentsSection: View {
    @Environment(Actions.self) private var actions
    let event: CalEvent
    var compact = false
    @State private var dropTargeted = false

    var body: some View {
        let svc = actions.attachments
        let files = svc.list(for: event)
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Label(files.isEmpty ? "Attachments" : "Attachments (\(files.count))", systemImage: "paperclip")
                    .font(.callout.weight(.semibold))
                Spacer()
                Button("Add File…") { svc.add(svc.chooseFiles(), to: event) }
                    .controlSize(.small)
            }
            ForEach(files) { f in AttachmentRow(record: f, event: event) }
            Text(files.isEmpty ? "Drop files here or use Add File…. Stored on this Mac. Authenticated remote Hermes panel users can download the full file." : "Stored on this Mac. Authenticated remote Hermes panel users can download the full file.")
                .font(.caption).foregroundStyle(.secondary)
            if let err = svc.lastError { Text(err).font(.caption).foregroundStyle(.red) }
        }
        .padding(compact ? 0 : 6)
        .background(dropTargeted ? Color.accentColor.opacity(0.12) : Color.clear, in: RoundedRectangle(cornerRadius: 6))
        .dropDestination(for: URL.self) { urls, _ in
            svc.add(urls.filter(\.isFileURL), to: event) > 0
        } isTargeted: { dropTargeted = $0 }
    }
}

struct AttachmentRow: View {
    @Environment(Actions.self) private var actions
    let record: AttachmentRecord
    let event: CalEvent

    var body: some View {
        let svc = actions.attachments
        HStack(spacing: 6) {
            Image(nsImage: svc.icon(record, for: event)).resizable().frame(width: 18, height: 18)
            VStack(alignment: .leading, spacing: 0) {
                Text(record.fileName).lineLimit(1).truncationMode(.middle)
                Text(ByteCountFormatter.string(fromByteCount: record.byteCount, countStyle: .file))
                    .font(.caption2).foregroundStyle(.secondary)
            }
            Spacer(minLength: 4)
            Button { svc.open(record, for: event) } label: { Image(systemName: "arrow.up.forward.square") }
                .buttonStyle(.borderless).help("Open")
            Button { svc.reveal(record, for: event) } label: { Image(systemName: "folder") }
                .buttonStyle(.borderless).help("Show in Finder")
            Button { svc.remove(record, from: event) } label: { Image(systemName: "trash") }
                .buttonStyle(.borderless).help("Remove attachment")
        }
        .font(.callout)
        .contentShape(Rectangle())
        .onTapGesture(count: 2) { svc.open(record, for: event) }
    }
}

/// Editor variant: for a new event, files wait in the draft and are copied after Save.
struct PendingAttachmentsSection: View {
    @Environment(Actions.self) private var actions
    @Binding var urls: [URL]
    @State private var dropTargeted = false

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Label("Attachments", systemImage: "paperclip").font(.callout.weight(.semibold))
                Spacer()
                Button("Add File…") { urls += actions.attachments.chooseFiles() }.controlSize(.small)
            }
            ForEach(urls, id: \.self) { u in
                HStack {
                    Image(nsImage: NSWorkspace.shared.icon(forFile: u.path)).resizable().frame(width: 18, height: 18)
                    Text(u.lastPathComponent).lineLimit(1).truncationMode(.middle)
                    Spacer()
                    Button { urls.removeAll { $0 == u } } label: { Image(systemName: "xmark.circle") }.buttonStyle(.borderless)
                }
            }
            Text("Files are copied when you save. 25 MB per file. Stored on this Mac. Authenticated remote Hermes panel users can download the full file.")
                .font(.caption).foregroundStyle(.secondary)
        }
        .padding(6)
        .background(dropTargeted ? Color.accentColor.opacity(0.12) : Color.clear, in: RoundedRectangle(cornerRadius: 6))
        .dropDestination(for: URL.self) { dropped, _ in
            let files = dropped.filter(\.isFileURL)
            urls += files
            return !files.isEmpty
        } isTargeted: { dropTargeted = $0 }
    }
}

// MARK: - Days view control (DEVELOPMENT.md §3)

struct DayCountPicker: View {
    @Environment(AppState.self) private var app

    var body: some View {
        @Bindable var app = app
        Picker("Days", selection: $app.dayCount) {
            ForEach(Array(DaySpan.range), id: \.self) { Text($0 == 1 ? "1 day" : "\($0) days").tag($0) }
        }
        .pickerStyle(.menu)
        .fixedSize()
        .help("Number of days shown (⌘+ / ⌘−)")
    }
}
