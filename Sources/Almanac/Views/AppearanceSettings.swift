import AppKit
import SwiftUI

/// Settings → Appearance (DEVELOPMENT.md "Settings UI"). Changes apply immediately on this Mac.
struct AppearanceSettings: View {
    @Environment(Preferences.self) private var prefs
    @Environment(\.almanacTheme) private var current
    @Environment(\.colorScheme) private var scheme

    static let quickAccents = ["#FF3B30", "#FF9500", "#FFCC00", "#34C759", "#00C7BE", "#007AFF", "#5E5CE6", "#FF2D55"]
    private let catalog = ThemeCatalog.bundled

    var body: some View {
        let selection = prefs.theme
        let theme = catalog.theme(selection.themeId)
        Form {
            Section("Theme") {
                LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 12), count: 3), spacing: 12) {
                    ForEach(catalog.themes) { t in
                        ThemeSwatch(theme: t, selected: t.id == theme.id,
                                    resolved: catalog.resolve(ThemeSelection(themeId: t.id, accentOverride: nil, appearance: selection.appearance),
                                                              system: scheme == .dark ? .dark : .light))
                            .onTapGesture { update { $0.themeId = t.id } }
                            .accessibilityLabel("\(t.name) theme")
                            .accessibilityAddTraits(t.id == theme.id ? [.isButton, .isSelected] : .isButton)
                    }
                }
                .padding(.vertical, 4)
            }

            Section("Accent") {
                HStack(spacing: 10) {
                    Button { update { $0.accentOverride = nil } } label: {
                        Text("Theme default").font(.caption)
                            .padding(.horizontal, 8).padding(.vertical, 3)
                            .background(Capsule().strokeBorder(selection.accentOverride == nil ? current.accentColor : .secondary.opacity(0.4)))
                    }
                    .buttonStyle(.plain)
                    ForEach(Self.quickAccents, id: \.self) { hex in
                        Circle().fill(Color(hex: hex)).frame(width: 18, height: 18)
                            .overlay(Circle().strokeBorder(.primary.opacity(selection.accentOverride == hex ? 0.9 : 0), lineWidth: 2).padding(-3))
                            .onTapGesture { update { $0.accentOverride = hex } }
                            .accessibilityLabel("Accent \(hex)")
                    }
                    ColorPicker("Custom", selection: customAccent, supportsOpacity: false)
                        .labelsHidden()
                        .help("Custom accent color")
                }
            }

            Section("Appearance") {
                Picker("Mode", selection: Binding(get: { selection.appearance }, set: { v in update { $0.appearance = v } })) {
                    Text("Auto").tag("auto")
                    Text("Light").tag("light")
                    Text("Dark").tag("dark")
                }
                .pickerStyle(.segmented)
                .disabled(theme.forcedAppearance != nil)
                if let forced = theme.forcedAppearance {
                    Text("\(theme.name) is always \(forced.rawValue).").font(.caption).foregroundStyle(.secondary)
                }
                Text("Your choice applies on this Mac.").font(.caption).foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
    }

    private var customAccent: Binding<Color> {
        Binding(
            get: { current.accentColor },
            set: { color in
                let hex = NSColor(color).usingColorSpace(.sRGB)?.hexString
                if let hex = HexColor.normalizedRGB(hex) { update { $0.accentOverride = hex } }
            })
    }

    private func update(_ change: (inout ThemeSelection) -> Void) {
        var s = prefs.theme
        change(&s)
        guard s != prefs.theme || !prefs.themeChosen else { return }
        prefs.themeChosen = true
        prefs.theme = s
    }
}

/// Mini preview tile: background, a sidebar strip, the accent, and one event block in the theme's style.
struct ThemeSwatch: View {
    let theme: ThemeDefinition
    let selected: Bool
    let resolved: ResolvedTheme

    var body: some View {
        VStack(spacing: 5) {
            HStack(spacing: 0) {
                Rectangle().fill(resolved.surface).frame(width: 22)
                    .overlay(alignment: .top) { Circle().fill(resolved.accentColor).frame(width: 8, height: 8).padding(.top, 8) }
                ZStack(alignment: .topLeading) {
                    resolved.background
                    VStack(spacing: 9) {
                        ForEach(0..<4, id: \.self) { _ in Rectangle().fill(resolved.gridLine).frame(height: 1) }
                    }
                    .padding(.top, 9)
                    HStack(spacing: 3) {
                        EventStyleDot(calendarHex: "#34C759")
                        Text("Lunch").font(.system(size: 9, weight: resolved.titleWeight, design: resolved.fontDesign))
                        Spacer(minLength: 0)
                    }
                    .padding(.leading, 5).padding(.vertical, 2)
                    .frame(width: 64)
                    .eventBlockFill("#34C759", radius: min(CGFloat(resolved.style.eventCornerRadius), 6))
                    .padding(.leading, 8).padding(.top, 14)
                }
            }
            .frame(height: 58)
            .clipShape(RoundedRectangle(cornerRadius: 8))
            .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(selected ? resolved.accentColor : .secondary.opacity(0.3),
                                                                      lineWidth: selected ? 2.5 : 1))
            .environment(\.almanacTheme, resolved)
            HStack(spacing: 3) {
                if selected { Image(systemName: "checkmark.circle.fill").foregroundStyle(resolved.accentColor) }
                Text(theme.name).font(.caption.weight(selected ? .semibold : .regular))
            }
        }
        .contentShape(Rectangle())
    }
}
