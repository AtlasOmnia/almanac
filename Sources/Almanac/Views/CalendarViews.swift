import AppKit
import SwiftUI

// MARK: - Day / Week / Days time grid

struct TimeGridView: View {
    @Environment(CalendarStore.self) private var store
    @Environment(Preferences.self) private var prefs
    @Environment(AppState.self) private var app
    @Environment(\.almanacTheme) private var theme
    let days: [Date]
    var minColumnWidth: CGFloat = 80
    @State private var scroll = ScrollPosition(edge: .top)
    @State private var gutterScroll = ScrollPosition(edge: .top)
    @State private var headerScroll = ScrollPosition(edge: .leading)

    static let headerHeight: CGFloat = 46

    var body: some View {
        let cal = Calendar.current
        let hourHeight = theme.hourHeight
        let start = cal.startOfDay(for: days.first ?? Date())
        let end = cal.date(byAdding: .day, value: days.count, to: start) ?? start
        let events = store.events(from: start, to: end)
        let placed = ReminderPlacement.place(store.reminders, days: days, enabled: app.remindersOnCalendar)
        let gutter: CGFloat = prefs.secondaryTimeZone == nil ? 56 : 104

        GeometryReader { geo in
            let layout = DaySpan.columnWidth(available: Double(max(geo.size.width - gutter, 1)),
                                             count: days.count, minimum: Double(minColumnWidth))
            let colW = CGFloat(layout.width)
            VStack(spacing: 0) {
                // Header: day names + all-day row scroll sideways with the columns; the gutter stays put.
                HStack(alignment: .top, spacing: 0) {
                    VStack(spacing: 0) {
                        gutterHeader.frame(height: Self.headerHeight)
                        Text("all-day").font(.caption2).foregroundStyle(theme.textSecondary).padding(.top, 2)
                    }
                    .frame(width: gutter)
                    ScrollView(.horizontal) {
                        VStack(spacing: 0) {
                            HStack(spacing: 0) {
                                ForEach(days, id: \.self) { DayHeader(day: $0).frame(width: colW, height: Self.headerHeight) }
                            }
                            AllDayRow(days: days, events: events.filter(\.isAllDay),
                                      reminders: placed.filter { $0.slot == .allDay }, columnWidth: colW)
                        }
                    }
                    .scrollIndicators(.hidden)
                    .scrollPosition($headerScroll)
                    .scrollDisabled(true)
                }
                .fixedSize(horizontal: false, vertical: true)
                .background(theme.surfaceAlt)
                Rectangle().fill(theme.gridLine).frame(height: 1)

                HStack(alignment: .top, spacing: 0) {
                    ScrollView(.vertical) {
                        HourGutter(day: start, hourHeight: hourHeight)
                    }
                    .scrollIndicators(.hidden)
                    .scrollPosition($gutterScroll)
                    .scrollDisabled(true)
                    .frame(width: gutter)
                    ScrollView(layout.scrolls ? [.horizontal, .vertical] : .vertical) {
                        HStack(alignment: .top, spacing: 0) {
                            ForEach(days, id: \.self) { day in
                                let dayStart = cal.startOfDay(for: day)
                                let dayEnd = cal.date(byAdding: .day, value: 1, to: dayStart)!
                                DayColumn(day: dayStart,
                                          events: events.filter { !$0.isAllDay && $0.start < dayEnd && $0.end > dayStart },
                                          reminders: placed.filter { $0.day == dayStart && $0.slot != .allDay },
                                          hourHeight: hourHeight)
                                    .frame(width: colW)
                            }
                        }
                    }
                    .scrollPosition($scroll)
                    .onScrollGeometryChange(for: CGPoint.self, of: { $0.contentOffset }) { _, p in
                        gutterScroll.scrollTo(y: p.y)
                        headerScroll.scrollTo(x: p.x)
                    }
                    .onAppear { scroll.scrollTo(y: 7 * hourHeight - 12) }
                }
                .background(theme.background)
            }
        }
        .fontDesign(theme.fontDesign)
    }

    @ViewBuilder private var gutterHeader: some View {
        if let tz = prefs.secondaryTimeZone {
            HStack(spacing: 2) {
                Text(TimeZone.current.abbreviation() ?? "").frame(maxWidth: .infinity)
                Text(tz.abbreviation() ?? "").frame(maxWidth: .infinity)
            }
            .font(.caption2.bold()).foregroundStyle(theme.textSecondary)
        } else {
            Color.clear.frame(height: 1)
        }
    }
}

struct DayHeader: View {
    @Environment(AppState.self) private var app
    @Environment(WeatherService.self) private var weather
    @Environment(\.almanacTheme) private var theme
    let day: Date

    var body: some View {
        let cal = Calendar.current
        let today = cal.isDateInToday(day)
        VStack(spacing: 2) {
            HStack(spacing: 4) {
                Text(day.formatted(.dateTime.weekday(.abbreviated))).font(.caption).foregroundStyle(theme.textSecondary)
                Text("\(cal.component(.day, from: day))")
                    .font(.title3.weight(today ? .bold : .regular))
                    .foregroundStyle(today ? Color.white : theme.textPrimary)
                    .padding(.horizontal, 6)
                    .background(Capsule().fill(today ? theme.accentColor : .clear))
            }
            if let w = weather.weather(for: day) {
                HStack(spacing: 3) {
                    Image(systemName: w.symbol).symbolRenderingMode(.multicolor)
                    Text("\(Int(w.high.rounded()))° / \(Int(w.low.rounded()))°")
                }
                .font(.caption2).foregroundStyle(theme.textSecondary)
            }
        }
        .contentShape(Rectangle())
        .onTapGesture(count: 2) { app.selectedDate = day; app.mode = .day }
        .onTapGesture { app.selectedDate = day }
    }
}

struct AllDayRow: View {
    @Environment(CalendarStore.self) private var store
    @Environment(\.almanacTheme) private var theme
    let days: [Date]
    let events: [CalEvent]
    var reminders: [PlacedReminder] = []
    let columnWidth: CGFloat

    var body: some View {
        let cal = Calendar.current
        HStack(alignment: .top, spacing: 0) {
            ForEach(days, id: \.self) { day in
                let s = cal.startOfDay(for: day)
                let e = cal.date(byAdding: .day, value: 1, to: s)!
                VStack(spacing: 2) {
                    ForEach(events.filter { $0.overlaps(s, e) }) { ev in
                        HStack(spacing: 3) {
                            EventStyleDot(calendarHex: store.colorHex(for: ev.calendarID))
                            Text(ev.title).font(theme.detailFont.weight(theme.titleWeight)).lineLimit(1)
                        }
                        .padding(.leading, 5).padding(.trailing, 4).padding(.vertical, 1)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .eventBlockFill(store.colorHex(for: ev.calendarID), isFree: ev.isFree,
                                        radius: min(4, CGFloat(theme.style.eventCornerRadius)))
                        .eventInteractions(ev)
                    }
                    ForEach(reminders.filter { $0.day == s }) { r in ReminderChip(placed: r) }
                }
                .padding(.horizontal, 2)
                .frame(width: columnWidth, alignment: .top)
                .frame(minHeight: 18, alignment: .top)
            }
        }
        .padding(.bottom, 4)
    }
}

struct HourGutter: View {
    @Environment(Preferences.self) private var prefs
    @Environment(\.almanacTheme) private var theme
    let day: Date
    let hourHeight: CGFloat

    var body: some View {
        VStack(spacing: 0) {
            ForEach(0..<24, id: \.self) { h in
                let t = Calendar.current.date(byAdding: .hour, value: h, to: day) ?? day
                HStack(spacing: 2) {
                    Text(h == 0 ? "" : t.formatted(.dateTime.hour()))
                        .frame(maxWidth: .infinity, alignment: .trailing)
                    if let tz = prefs.secondaryTimeZone {
                        Text(Fmt.time(t, tz: tz)).opacity(0.65)
                            .frame(maxWidth: .infinity, alignment: .trailing)
                    }
                }
                .font(.caption2.monospacedDigit())
                .foregroundStyle(theme.textSecondary)
                .padding(.trailing, 6)
                .offset(y: -6)
                .frame(height: hourHeight, alignment: .top)
            }
        }
    }
}

struct DayColumn: View {
    @Environment(AppState.self) private var app
    @Environment(Actions.self) private var actions
    @Environment(TravelService.self) private var travel
    @Environment(CalendarStore.self) private var store
    @Environment(Preferences.self) private var prefs
    @Environment(\.almanacTheme) private var theme
    let day: Date
    let events: [CalEvent]
    var reminders: [PlacedReminder] = []
    let hourHeight: CGFloat

    var body: some View {
        let cal = Calendar.current
        let dayEnd = cal.date(byAdding: .day, value: 1, to: day)!
        let spans: [(start: Double, end: Double)] = events.map { e in
            let s = max(e.start, day).timeIntervalSince(day) / 60
            let en = min(e.end, dayEnd).timeIntervalSince(day) / 60
            return (s, max(en, s + 20))
        }
        // Reminder chips take part in the overlap layout after the events (30 min tall, visual only).
        let reminderSpans: [(start: Double, end: Double)] = reminders.map { r in
            if case .timed(let m) = r.slot { return (min(m, 1440 - PlacedReminder.gridMinutes), min(m, 1440 - PlacedReminder.gridMinutes) + PlacedReminder.gridMinutes) }
            return (0, PlacedReminder.gridMinutes)
        }
        let allSlots = EventLayout.columns(for: spans + reminderSpans)
        let slots = Array(allSlots.prefix(spans.count))
        let reminderSlots = Array(allSlots.dropFirst(spans.count))
        let isToday = cal.isDateInToday(day)
        let isWeekend = cal.isDateInWeekend(day)
        let workStart = min(max(prefs.workdayStartHour, 0), 24)
        let workEnd = min(max(prefs.workdayEndHour, workStart), 24)

        GeometryReader { geo in
            let colWidth = geo.size.width
            ZStack(alignment: .topLeading) {
                // Shading: today, weekend, hours outside the working day.
                if isToday { Rectangle().fill(theme.today) }
                if isWeekend { Rectangle().fill(theme.weekendShade) }
                Rectangle().fill(theme.offHoursShade).frame(height: CGFloat(workStart) * hourHeight)
                Rectangle().fill(theme.offHoursShade).frame(height: CGFloat(24 - workEnd) * hourHeight)
                    .offset(y: CGFloat(workEnd) * hourHeight)
                VStack(spacing: 0) {
                    ForEach(0..<24, id: \.self) { h in
                        Rectangle().fill(Color.clear)
                            .frame(height: hourHeight)
                            .overlay(alignment: .top) { Rectangle().fill(theme.gridLine).frame(height: 1) }
                            .contentShape(Rectangle())
                            .onTapGesture(count: 2) {
                                app.editing = EventDraft(new: cal.date(byAdding: .hour, value: h, to: day)!)
                            }
                    }
                }
                ForEach(Array(events.enumerated()), id: \.element.id) { i, e in
                    let width = (colWidth - 4) / CGFloat(slots[i].columnCount)
                    let x = 2 + CGFloat(slots[i].column) * width
                    let y = CGFloat(spans[i].start) / 60 * hourHeight
                    let height = CGFloat(spans[i].end - spans[i].start) / 60 * hourHeight - 2
                    let setting = travel.setting(for: e)
                    if !setting.blockInCalendar, let t = travel.estimate(for: e, dayEvents: events) {
                        let th = CGFloat(t.minutes) / 60 * hourHeight
                        TravelBlock(estimate: t, color: store.color(for: e.calendarID))
                            .frame(width: max(width - 2, 10), height: min(th, y))
                            .offset(x: x, y: max(0, y - th))
                    }
                    EventBlock(event: e, height: height, hourHeight: hourHeight, dayWidth: colWidth,
                               continuesAfter: e.end > dayEnd,
                               onMove: { m, d in actions.move(e, minutes: m, days: d) },
                               onResize: { m in actions.resize(e, minutes: m) })
                        .frame(width: max(width - 2, 10), alignment: .top)
                        .offset(x: x, y: y + 1)
                }
                ForEach(Array(reminders.enumerated()), id: \.element.id) { i, r in
                    let width = (colWidth - 4) / CGFloat(reminderSlots[i].columnCount)
                    let x = 2 + CGFloat(reminderSlots[i].column) * width
                    let y = CGFloat(reminderSpans[i].start) / 60 * hourHeight
                    ReminderChip(placed: r)
                        .frame(width: max(width - 2, 10), height: CGFloat(PlacedReminder.gridMinutes) / 60 * hourHeight - 2, alignment: .top)
                        .offset(x: x, y: y + 1)
                }
                if isToday {
                    TimelineView(.periodic(from: .now, by: 60)) { ctx in
                        let minutes = ctx.date.timeIntervalSince(day) / 60
                        HStack(spacing: 0) {
                            Circle().fill(theme.nowLine).frame(width: 8, height: 8)
                            Rectangle().fill(theme.nowLine).frame(height: 1.5)
                        }
                        .offset(x: -4, y: CGFloat(minutes) / 60 * hourHeight - 4)
                    }
                    .allowsHitTesting(false)
                }
            }
        }
        .frame(height: hourHeight * 24)
        .overlay(alignment: .leading) { Rectangle().fill(theme.gridLine).frame(width: 1) }
    }
}

struct TravelBlock: View {
    @Environment(\.almanacTheme) private var theme
    let estimate: TravelEstimate
    let color: Color

    var body: some View {
        let r = CGFloat(theme.style.eventCornerRadius)
        HStack(spacing: 3) {
            Image(systemName: estimate.transport.symbol)
            Text("\(estimate.minutes) min")
        }
        .font(.caption2)
        .foregroundStyle(theme.textSecondary)
        .padding(.horizontal, 4)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background(
            RoundedRectangle(cornerRadius: r)
                .strokeBorder(color.opacity(0.6), style: StrokeStyle(lineWidth: 1, dash: [3, 3]))
                .background(color.opacity(0.07), in: RoundedRectangle(cornerRadius: r))
        )
        .allowsHitTesting(false)
    }
}

struct EventBlock: View {
    @Environment(CalendarStore.self) private var store
    @Environment(\.almanacTheme) private var theme
    let event: CalEvent
    let height: CGFloat
    let hourHeight: CGFloat
    let dayWidth: CGFloat
    var continuesAfter = false
    var onMove: (Int, Int) -> Void
    var onResize: (Int) -> Void

    @State private var drag: CGSize = .zero
    @State private var resize: CGFloat = 0
    @State private var hovering = false
    @State private var cancelled = false
    @State private var escapeMonitor: Any?

    private var moveMinutes: Int { DragMath.snappedMinutes(Double(drag.height / hourHeight * 60)) }
    private var moveDays: Int { dayWidth > 0 ? Int((drag.width / dayWidth).rounded()) : 0 }
    private var resizeMinutes: Int { DragMath.snappedMinutes(Double(resize / hourHeight * 60)) }
    private var isDragging: Bool { drag != .zero || resize != 0 }
    private var canResize: Bool {
        ResizeHandle.allowed(editable: event.editable, isAllDay: event.isAllDay, continuesAfter: continuesAfter)
    }

    var body: some View {
        let color = store.color(for: event.calendarID)
        let hex = store.colorHex(for: event.calendarID)
        // Preview never shorter than the 15-minute minimum.
        let previewEnd = DragMath.resized(start: event.start, end: event.end, minutes: resizeMinutes)
        let previewHeight = resize != 0
            ? max(height + CGFloat(previewEnd.timeIntervalSince(event.end) / 3600) * hourHeight, hourHeight / 4)
            : height

        let compact = previewHeight < theme.metrics.eventTitleSize * 2.8
        VStack(alignment: .leading, spacing: 1) {
            HStack(spacing: 3) {
                EventStyleDot(calendarHex: hex)
                Text(event.title).font(theme.titleFont).lineLimit(compact ? 1 : 2)
                if event.isRecurring { Image(systemName: "repeat").font(.system(size: 8)) }
                if compact { Text(timeLabel).font(theme.detailFont).opacity(0.75).lineLimit(1) }
            }
            if !compact { Text(timeLabel).font(theme.detailFont).opacity(0.75) }
            if let loc = event.location, !loc.isEmpty, height > 44 {
                Text(loc).font(theme.detailFont).opacity(0.75).lineLimit(1)
            }
            if event.conference != nil, height > 56 {
                Image(systemName: "video.fill").font(.caption2)
                    .foregroundStyle(theme.style.eventStyle == .filled ? AnyShapeStyle(.primary) : AnyShapeStyle(color))
            }
        }
        .padding(.leading, 6).padding(.trailing, 3).padding(.vertical, 2)
        .frame(maxWidth: .infinity, alignment: .topLeading)
        .frame(height: previewHeight, alignment: .top)
        .eventBlockFill(hex, isFree: event.isFree, emphasized: isDragging)
        .shadow(radius: isDragging ? 4 : 0)
        .overlay(alignment: .bottom) { if canResize { resizeHandle(blockHeight: previewHeight) } }
        .onHover { hovering = $0 }
        .eventInteractions(event)
        .offset(x: CGFloat(moveDays) * dayWidth, y: CGFloat(moveMinutes) / 60 * hourHeight)
        .gesture(DragGesture(minimumDistance: 4, coordinateSpace: .global)
            .onChanged { v in
                if drag == .zero { beginDrag() }
                if !cancelled { drag = v.translation }
            }
            .onEnded { _ in
                let (m, d) = (moveMinutes, moveDays)
                let wasCancelled = endDrag()
                if !wasCancelled, m != 0 || d != 0 { onMove(m, d) }
            }, including: event.editable ? .all : .subviews)
        .help(event.editable ? (canResize ? "Drag to move · drag the bottom edge to change the end time" : "Drag to move")
                             : "Read-only calendar")
    }

    /// Bottom-edge grab handle (DEVELOPMENT.md §1): visible on hover, resize cursor, end-only drag.
    private func resizeHandle(blockHeight: CGFloat) -> some View {
        let zone = CGFloat(ResizeHandle.zoneHeight(blockHeight: Double(blockHeight)))
        return ZStack(alignment: .bottom) {
            Color.white.opacity(0.001)
            Capsule().fill(.primary.opacity(0.5))
                .frame(width: 24, height: 3)
                .padding(.bottom, 2)
                .opacity(hovering || resize != 0 ? 1 : 0)
        }
        .frame(height: zone)
        .pointerStyle(.rowResize)
        .highPriorityGesture(DragGesture(minimumDistance: 1, coordinateSpace: .global)
            .onChanged { v in
                if resize == 0 && !cancelled { beginDrag() }
                if !cancelled { resize = v.translation.height == 0 ? 0.0001 : v.translation.height }
            }
            .onEnded { _ in
                let m = resizeMinutes
                let wasCancelled = endDrag()
                if !wasCancelled, m != 0 { onResize(m) }
            })
        .accessibilityLabel("Resize \(event.title)")
    }

    /// Escape cancels a move or resize in progress.
    private func beginDrag() {
        guard escapeMonitor == nil else { return }
        escapeMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { ev in
            guard ev.keyCode == 53 else { return ev }
            cancelled = true
            drag = .zero
            resize = 0
            return nil
        }
    }

    private func endDrag() -> Bool {
        let wasCancelled = cancelled
        if let m = escapeMonitor { NSEvent.removeMonitor(m) }
        escapeMonitor = nil
        cancelled = false
        drag = .zero
        resize = 0
        return wasCancelled
    }

    private var timeLabel: String {
        if drag != .zero {
            let (s, _) = DragMath.moved(start: event.start, end: event.end, minutes: moveMinutes, days: moveDays)
            return "\(Fmt.day(s)) \(Fmt.time(s))"
        }
        if resize != 0 {
            return "\(Fmt.time(event.start)) – \(Fmt.time(DragMath.resized(start: event.start, end: event.end, minutes: resizeMinutes)))"
        }
        return Fmt.time(event.start)
    }
}

// MARK: - Month

struct MonthView: View {
    @Environment(CalendarStore.self) private var store
    @Environment(AppState.self) private var app
    @Environment(\.almanacTheme) private var theme

    var body: some View {
        let cal = Calendar.current
        let grid = cal.monthGrid(for: app.selectedDate)
        let end = cal.date(byAdding: .day, value: 1, to: grid.last!)!
        let events = store.events(from: grid.first!, to: end)
        let placed = ReminderPlacement.place(store.reminders, days: grid, enabled: app.remindersOnCalendar)
        let month = cal.component(.month, from: app.selectedDate)

        VStack(spacing: 0) {
            HStack(spacing: 0) {
                ForEach(Array(cal.orderedShortWeekdaySymbols.enumerated()), id: \.offset) { _, s in
                    Text(s).font(.caption.bold()).foregroundStyle(theme.textSecondary).frame(maxWidth: .infinity)
                }
            }
            .padding(.vertical, 6)
            .background(theme.surfaceAlt)
            Rectangle().fill(theme.gridLine).frame(height: 1)
            GeometryReader { geo in
                let h = geo.size.height / 6
                let w = geo.size.width / 7
                VStack(spacing: 0) {
                    ForEach(0..<6, id: \.self) { row in
                        HStack(spacing: 0) {
                            ForEach(0..<7, id: \.self) { col in
                                let day = grid[row * 7 + col]
                                let next = cal.date(byAdding: .day, value: 1, to: day)!
                                MonthCell(day: day,
                                          inMonth: cal.component(.month, from: day) == month,
                                          events: events.filter { $0.overlaps(day, next) },
                                          reminders: placed.filter { $0.day == cal.startOfDay(for: day) },
                                          allEvents: events,
                                          height: h, width: w)
                                    .frame(width: w, height: h)
                            }
                        }
                    }
                }
            }
            .background(theme.background)
        }
        .fontDesign(theme.fontDesign)
    }
}

struct MonthCell: View {
    @Environment(AppState.self) private var app
    @Environment(WeatherService.self) private var weather
    @Environment(CalendarStore.self) private var store
    @Environment(Actions.self) private var actions
    @Environment(\.almanacTheme) private var theme
    let day: Date
    let inMonth: Bool
    let events: [CalEvent]
    var reminders: [PlacedReminder] = []
    let allEvents: [CalEvent]
    let height: CGFloat
    var width: CGFloat = 200
    @State private var dropTarget = false
    @State private var showDayList = false

    var body: some View {
        let cal = Calendar.current
        let today = cal.isDateInToday(day)
        let selected = cal.isDate(day, inSameDayAs: app.selectedDate)
        let line = CGFloat(theme.metrics.eventTitleSize) + 5
        let maxLines = max(0, Int((height - 26) / line))
        let total = events.count + reminders.count
        let shown = total > maxLines ? max(0, maxLines - 1) : total

        VStack(alignment: .leading, spacing: 2) {
            HStack {
                Text("\(cal.component(.day, from: day))")
                    .font(.callout.weight(today ? .bold : .regular))
                    .foregroundStyle(today ? Color.white : inMonth ? theme.textPrimary : theme.textSecondary.opacity(0.6))
                    .padding(.horizontal, 5)
                    .background(Capsule().fill(today ? theme.accentColor : .clear))
                Spacer()
                if let w = weather.weather(for: day) {
                    Image(systemName: w.symbol).symbolRenderingMode(.multicolor).font(.caption2)
                    Text("\(Int(w.high.rounded()))°").font(.caption2).foregroundStyle(theme.textSecondary)
                }
            }
            ForEach(events.prefix(shown)) { e in
                MonthEventChip(event: e, showTime: width > 120)
                    .eventInteractions(e)
                    .draggable(e.id)
            }
            ForEach(reminders.prefix(max(0, shown - events.count))) { r in ReminderChip(placed: r) }
            if total > shown {
                Button("+\(total - shown) more") { showDayList = true }
                    .buttonStyle(.plain)
                    .font(.caption2.weight(.medium)).foregroundStyle(theme.accentColor)
                    .help("Show all events on this day")
                    .popover(isPresented: $showDayList, arrowEdge: .trailing) {
                        DayEventList(day: day, events: events, reminders: reminders)
                    }
            }
            Spacer(minLength: 0)
        }
        .padding(4)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background {
            ZStack {
                if cal.isDateInWeekend(day) { theme.weekendShade }
                if today { theme.today }
                if selected { theme.accentColor.opacity(0.08) }
                if dropTarget { theme.accentColor.opacity(0.18) }
            }
        }
        .overlay(Rectangle().stroke(theme.gridLine, lineWidth: 0.5))
        .contentShape(Rectangle())
        .onTapGesture(count: 2) { app.selectedDate = day; app.mode = .day }
        .onTapGesture { app.selectedDate = day }
        .dropDestination(for: String.self) { ids, _ in
            guard let id = ids.first, let e = allEvents.first(where: { $0.id == id }), e.editable else { return false }
            actions.moveToDay(e, day: day)
            return true
        } isTargeted: { dropTarget = $0 }
    }
}

/// A month-view event in the theme's event style, at reduced height.
struct MonthEventChip: View {
    @Environment(CalendarStore.self) private var store
    @Environment(\.almanacTheme) private var theme
    let event: CalEvent
    var showTime = true

    var body: some View {
        let hex = store.colorHex(for: event.calendarID)
        HStack(spacing: 3) {
            EventStyleDot(calendarHex: hex)
            Text(event.title).font(theme.detailFont.weight(theme.titleWeight))
            Spacer(minLength: 0)
            if showTime && !event.isAllDay { Text(Fmt.time(event.start)).font(theme.detailFont).opacity(0.75) }
        }
        .lineLimit(1)
        .padding(.leading, theme.style.eventStyle == .bar ? 5 : 3).padding(.trailing, 3)
        .eventBlockFill(hex, isFree: event.isFree, radius: min(4, CGFloat(theme.style.eventCornerRadius)))
    }
}

/// Every event of one day, opened from a month cell's "+N more".
struct DayEventList: View {
    @Environment(AppState.self) private var app
    @Environment(\.almanacTheme) private var theme
    let day: Date
    let events: [CalEvent]
    var reminders: [PlacedReminder] = []

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Text(day.formatted(.dateTime.weekday(.wide).month(.wide).day())).font(.headline)
                Spacer()
                Button("Open Day") { app.selectedDate = day; app.mode = .day }
                    .buttonStyle(.borderless)
            }
            Divider()
            ScrollView {
                VStack(alignment: .leading, spacing: 4) {
                    ForEach(events) { e in
                        MonthEventChip(event: e).padding(.vertical, 1).eventInteractions(e)
                    }
                    ForEach(reminders) { r in ReminderChip(placed: r).padding(.vertical, 1) }
                }
            }
            .frame(maxHeight: 360)
        }
        .padding(12)
        .frame(width: 280)
        .fontDesign(theme.fontDesign)
    }
}

// MARK: - Year

struct YearView: View {
    @Environment(CalendarStore.self) private var store
    @Environment(AppState.self) private var app
    @Environment(\.almanacTheme) private var theme

    var body: some View {
        let cal = Calendar.current
        let year = cal.dateInterval(of: .year, for: app.selectedDate)!
        let busy = store.busyDays(from: year.start, to: year.end)
        let months = (0..<12).compactMap { cal.date(byAdding: .month, value: $0, to: year.start) }

        ScrollView {
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 170, maximum: 260), spacing: 24)], spacing: 24) {
                ForEach(months, id: \.self) { m in
                    VStack(alignment: .leading, spacing: 6) {
                        Button(m.formatted(.dateTime.month(.wide))) { app.selectedDate = m; app.mode = .month }
                            .buttonStyle(.plain)
                            .font(.headline)
                            .foregroundStyle(cal.isDate(m, equalTo: Date(), toGranularity: .month) ? theme.accentColor : theme.textPrimary)
                        MiniMonthView(month: m, selected: app.selectedDate, busyDays: busy) { d in
                            app.selectedDate = d
                            app.mode = .day
                        }
                    }
                }
            }
            .padding(24)
        }
        .background(theme.background)
        .fontDesign(theme.fontDesign)
    }
}
