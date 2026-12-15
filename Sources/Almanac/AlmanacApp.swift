import AppKit
import SwiftUI

@main
struct AlmanacApp: App {
    @State private var prefs: Preferences
    @State private var store: CalendarStore
    @State private var weather = WeatherService()
    @State private var travel: TravelService
    @State private var app: AppState
    @State private var actions: Actions

    init() {
        HermesCommand.runIfRequested()  // headless Hermes request: handles it and exits
        let demo = SmokeTest.outputDir != nil || ProcessInfo.processInfo.arguments.contains("--demo")
        let prefs = Preferences.shared
        let store = CalendarStore(prefs: prefs, demo: demo)
        let travel = TravelService(prefs: prefs, demo: demo)
        let app = AppState()
        _prefs = State(initialValue: prefs)
        _store = State(initialValue: store)
        _travel = State(initialValue: travel)
        _app = State(initialValue: app)
        _actions = State(initialValue: Actions(store: store, travel: travel, app: app, prefs: prefs))
        IntentContext.store = store   // Siri / Shortcuts (Store/Intents.swift)
        IntentContext.app = app
        IntentContext.prefs = prefs
    }

    private var env: Env { Env(prefs: prefs, store: store, weather: weather, travel: travel, app: app, actions: actions) }

    var body: some Scene {
        WindowGroup(store.isDemo ? "Almanac (Demo)" : "Almanac", id: "main") {
            ContentView()
                .frame(minWidth: 980, minHeight: 640)
                .modifier(env)
                .task {
                    if SmokeTest.outputDir == nil { await store.requestAccess() }
                    await SmokeTest.run(store: store, app: app, weather: weather, travel: travel, actions: actions, prefs: prefs)
                }
                .task(id: "\(prefs.weatherCity)|\(prefs.useFahrenheit)") {
                    guard !store.isDemo else { return }
                    await weather.refresh(city: prefs.weatherCity, fahrenheit: prefs.useFahrenheit)
                }
        }
        .defaultLaunchBehavior(.presented)
        .restorationBehavior(.disabled)
        .commands {
            CommandGroup(replacing: .newItem) {
                Button("New Event…") { app.editing = EventDraft(new: .nextHour) }
                    .keyboardShortcut("n")
                Button("Quick Add…") { app.quickAddFocusRequest += 1 }
                    .keyboardShortcut("l")
            }
            CommandGroup(replacing: .printItem) {
                Button("Print…") { PrintService.printCurrent(store: store, app: app) }
                    .keyboardShortcut("p")
                Button("Export as PDF…") { PrintService.exportPDF(store: store, app: app) }
                    .keyboardShortcut("p", modifiers: [.command, .shift])
            }
            CommandGroup(after: .textEditing) {
                Button("Find Events…") { app.searchFocusRequest += 1 }.keyboardShortcut("f")
            }
            CommandMenu("Go") {
                Button("Today") { app.goToday() }.keyboardShortcut("t")
                Button("Previous") { app.step(-1) }.keyboardShortcut(.leftArrow, modifiers: .command)
                Button("Next") { app.step(1) }.keyboardShortcut(.rightArrow, modifiers: .command)
                Divider()
                Button("Day") { app.mode = .day }.keyboardShortcut("1")
                Button("Week") { app.mode = .week }.keyboardShortcut("2")
                Button("Month") { app.mode = .month }.keyboardShortcut("3")
                Button("Year") { app.mode = .year }.keyboardShortcut("4")
                Button("List") { app.mode = .list }.keyboardShortcut("6")
                Button("Days (\(app.dayCount))") { app.mode = .days }.keyboardShortcut("5")
                Button("Show More Days") { app.changeDayCount(by: 1) }
                    .keyboardShortcut("=", modifiers: .command)
                    .disabled(app.mode != .days || app.dayCount >= DaySpan.range.upperBound)
                Button("Show Fewer Days") { app.changeDayCount(by: -1) }
                    .keyboardShortcut("-", modifiers: .command)
                    .disabled(app.mode != .days || app.dayCount <= DaySpan.range.lowerBound)
                Divider()
                Button("Share Availability…") { app.showAvailability = true }
                    .keyboardShortcut("a", modifiers: [.command, .shift])
                Button("Toggle Reminders") { app.showReminders.toggle() }
                    .keyboardShortcut("r", modifiers: [.command, .option])
                Toggle("Show Reminders on Calendar", isOn: Binding(get: { app.remindersOnCalendar },
                                                                  set: { app.remindersOnCalendar = $0 }))
                    .keyboardShortcut("r", modifiers: [.command, .shift])
            }
        }

        MenuBarExtra("Almanac", systemImage: "calendar") {
            MenuBarView().modifier(env)
        }
        .menuBarExtraStyle(.window)

        Settings {
            SettingsView().modifier(env)
        }
    }
}

struct Env: ViewModifier {
    let prefs: Preferences
    let store: CalendarStore
    let weather: WeatherService
    let travel: TravelService
    let app: AppState
    let actions: Actions

    func body(content: Content) -> some View {
        content
            .modifier(ThemedRoot())  // must sit inside .environment(prefs): it reads Preferences
            .environment(prefs)
            .environment(store)
            .environment(weather)
            .environment(travel)
            .environment(app)
            .environment(actions)
    }
}
