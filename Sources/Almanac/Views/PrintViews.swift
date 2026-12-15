import AppKit
import PDFKit
import SwiftUI

// §10 Printing: File → Print… (⌘P) prints the current view; File → Export as PDF… saves it.
// Pages are drawn by SwiftUI into a vector PDF (selectable text), then handed to the system print panel.

@MainActor enum PrintService {
    static let letterPortrait = CGSize(width: 612, height: 792)
    static let letterLandscape = CGSize(width: 792, height: 612)

    /// PDF of the current view. Black-on-white with calendar colour bars, whatever the app theme.
    static func pdf(store: CalendarStore, app: AppState, now: Date = Date()) -> Data {
        let plan = PrintPlan.make(mode: app.mode, selected: app.selectedDate, visibleDays: app.visibleDays, listSpan: app.listSpan)
        let events = store.events(from: plan.start, to: plan.end)
        let reminders = app.remindersOnCalendar ? store.reminders.filter { $0.due.map { $0 >= plan.start && $0 < plan.end } ?? false } : []
        var pages: [AnyView] = []
        let size: CGSize
        switch plan.layout {
        case .month:
            size = letterLandscape
            pages = [AnyView(PrintMonthPage(plan: plan, events: events, store: store))]
        case .agenda:
            size = letterPortrait
            let span = Calendar.current.dateComponents([.day], from: plan.start, to: plan.end).day ?? 1
            let days = Agenda.days(events: events, reminders: reminders, from: plan.start, span: span)
            let split = PrintPagination.pages(days)
            pages = split.enumerated().map { i, p in
                AnyView(PrintAgendaPage(plan: plan, page: p, number: i + 1, of: split.count, store: store, now: now))
            }
        }
        let data = NSMutableData()
        var box = CGRect(origin: .zero, size: size)
        guard let consumer = CGDataConsumer(data: data as CFMutableData),
              let ctx = CGContext(consumer: consumer, mediaBox: &box, nil) else { return Data() }
        for page in pages {
            let r = ImageRenderer(content: page.frame(width: size.width, height: size.height).environment(\.colorScheme, .light))
            r.proposedSize = ProposedViewSize(size)
            r.render { _, draw in
                ctx.beginPDFPage(nil)
                draw(ctx)
                ctx.endPDFPage()
            }
        }
        ctx.closePDF()
        return data as Data
    }

    static func printCurrent(store: CalendarStore, app: AppState) {
        guard let doc = PDFDocument(data: pdf(store: store, app: app)) else { return }
        let info = NSPrintInfo.shared.copy() as! NSPrintInfo
        info.orientation = doc.page(at: 0).map { $0.bounds(for: .mediaBox).width > $0.bounds(for: .mediaBox).height } == true ? .landscape : .portrait
        info.topMargin = 0; info.bottomMargin = 0; info.leftMargin = 0; info.rightMargin = 0
        guard let op = doc.printOperation(for: info, scalingMode: .pageScaleToFit, autoRotate: true) else { return }
        op.jobTitle = "Almanac – \(app.title)"
        op.runModal(for: NSApp.keyWindow ?? NSWindow(), delegate: nil, didRun: nil, contextInfo: nil)
    }

    static func exportPDF(store: CalendarStore, app: AppState) {
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.pdf]
        panel.nameFieldStringValue = "Almanac \(app.title).pdf".replacingOccurrences(of: "/", with: "-")
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do { try pdf(store: store, app: app).write(to: url) } catch { store.lastError = "Couldn't save the PDF: \(error.localizedDescription)" }
    }
}

// MARK: - Pages

private struct PrintHeader: View {
    let title: String
    var subtitle: String = ""
    var body: some View {
        HStack(alignment: .firstTextBaseline) {
            Text(title).font(.system(size: 20, weight: .bold))
            Spacer()
            Text(subtitle).font(.system(size: 9)).foregroundStyle(.gray)
        }
        .padding(.bottom, 6)
        .overlay(alignment: .bottom) { Rectangle().fill(.black).frame(height: 1) }
    }
}

struct PrintAgendaPage: View {
    let plan: PrintPlan
    let page: PrintPage
    let number: Int
    let of: Int
    let store: CalendarStore
    let now: Date

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            PrintHeader(title: plan.title, subtitle: of > 1 ? "Page \(number) of \(of)" : "")
            if page.blocks.isEmpty {
                Text("Nothing scheduled.").font(.system(size: 11)).foregroundStyle(.gray).padding(.top, 14)
            }
            ForEach(Array(page.blocks.enumerated()), id: \.offset) { _, b in
                Text(b.day.formatted(.dateTime.weekday(.wide).month(.wide).day()) + (b.continued ? " (continued)" : ""))
                    .font(.system(size: 12, weight: .semibold))
                    .padding(.top, 10).padding(.bottom, 3)
                ForEach(b.events) { e in
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        Text(Agenda.timeLabel(e, on: b.day)).font(.system(size: 10).monospacedDigit())
                            .frame(width: 70, alignment: .trailing)
                        RoundedRectangle(cornerRadius: 1).fill(store.color(for: e.calendarID)).frame(width: 3, height: 11)
                        VStack(alignment: .leading, spacing: 1) {
                            Text(e.title.isEmpty ? "Untitled" : e.title).font(.system(size: 10.5, weight: .medium)).lineLimit(1)
                            if let l = e.location, !l.isEmpty {
                                Text(l).font(.system(size: 9)).foregroundStyle(.gray).lineLimit(1)
                            }
                        }
                        Spacer(minLength: 0)
                        if !e.isAllDay, e.start >= Calendar.current.startOfDay(for: b.day) {
                            Text("– \(Fmt.time(e.end))").font(.system(size: 9).monospacedDigit()).foregroundStyle(.gray)
                        }
                    }
                    .padding(.vertical, 1.5)
                }
                ForEach(b.reminders) { r in
                    HStack(spacing: 8) {
                        Text(r.dueHasTime ? r.due.map { Fmt.time($0) } ?? "" : "").font(.system(size: 10).monospacedDigit())
                            .frame(width: 70, alignment: .trailing)
                        Image(systemName: "square").font(.system(size: 9))
                        Text(r.title).font(.system(size: 10.5)).lineLimit(1)
                        Spacer(minLength: 0)
                    }
                    .padding(.vertical, 1.5)
                }
            }
            Spacer(minLength: 0)
            Text("Printed \(now.formatted(date: .abbreviated, time: .shortened)) · Almanac").font(.system(size: 8)).foregroundStyle(.gray)
        }
        .foregroundStyle(.black)
        .padding(36)
        .background(.white)
    }
}

struct PrintMonthPage: View {
    let plan: PrintPlan
    let events: [CalEvent]
    let store: CalendarStore

    var body: some View {
        let cal = Calendar.current
        let grid = cal.monthGrid(for: plan.start)
        let rows = grid.count / 7
        let month = cal.component(.month, from: plan.start)
        VStack(alignment: .leading, spacing: 0) {
            PrintHeader(title: plan.title)
            HStack(spacing: 0) {
                ForEach(Array(cal.orderedShortWeekdaySymbols.enumerated()), id: \.offset) { _, s in
                    Text(s).font(.system(size: 9, weight: .semibold)).frame(maxWidth: .infinity)
                }
            }
            .padding(.vertical, 4)
            GeometryReader { geo in
                let h = geo.size.height / CGFloat(rows)
                VStack(spacing: 0) {
                    ForEach(0..<rows, id: \.self) { row in
                        HStack(spacing: 0) {
                            ForEach(0..<7, id: \.self) { col in
                                let day = grid[row * 7 + col]
                                let next = cal.date(byAdding: .day, value: 1, to: day)!
                                let dayEvents = events.filter { $0.overlaps(day, next) }
                                let fits = max(0, Int((h - 16) / 10.5))
                                VStack(alignment: .leading, spacing: 0.5) {
                                    Text("\(cal.component(.day, from: day))").font(.system(size: 9, weight: .semibold))
                                        .foregroundStyle(cal.component(.month, from: day) == month ? .black : .gray)
                                    ForEach(dayEvents.prefix(dayEvents.count > fits ? max(0, fits - 1) : fits)) { e in
                                        HStack(spacing: 2) {
                                            Rectangle().fill(store.color(for: e.calendarID)).frame(width: 2, height: 8)
                                            Text((e.isAllDay ? "" : Fmt.time(e.start) + " ") + e.title).font(.system(size: 7.5)).lineLimit(1)
                                        }
                                    }
                                    if dayEvents.count > fits {
                                        Text("+\(dayEvents.count - max(0, fits - 1)) more").font(.system(size: 7)).foregroundStyle(.gray)
                                    }
                                    Spacer(minLength: 0)
                                }
                                .padding(3)
                                .frame(width: geo.size.width / 7, height: h, alignment: .topLeading)
                                .overlay(Rectangle().stroke(Color.gray.opacity(0.6), lineWidth: 0.5))
                            }
                        }
                    }
                }
            }
        }
        .foregroundStyle(.black)
        .padding(30)
        .background(.white)
    }
}
