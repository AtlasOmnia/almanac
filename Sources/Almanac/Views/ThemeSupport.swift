import SwiftUI

// SwiftUI glue for DEVELOPMENT.md. The resolved theme flows through the environment as `\.almanacTheme`.

private struct AlmanacThemeKey: EnvironmentKey {
    static let defaultValue: ResolvedTheme = ThemeCatalog.bundled.resolve(.default, system: .light)
}

extension EnvironmentValues {
    var almanacTheme: ResolvedTheme {
        get { self[AlmanacThemeKey.self] }
        set { self[AlmanacThemeKey.self] = newValue }
    }
}

extension ResolvedTheme {
    var accentColor: Color { Color(hex: accent) }
    var background: Color { Color(hex: palette.background) }
    var surface: Color { Color(hex: palette.surface) }
    var surfaceAlt: Color { Color(hex: palette.surfaceAlt) }
    var gridLine: Color { Color(hex: palette.gridLine) }
    var textPrimary: Color { Color(hex: palette.textPrimary) }
    var textSecondary: Color { Color(hex: palette.textSecondary) }
    var today: Color { Color(hex: todayHighlight) }
    var weekendShade: Color { Color(hex: palette.weekendShade) }
    var offHoursShade: Color { Color(hex: palette.offHoursShade) }
    var nowLine: Color { Color(hex: palette.nowLine) }
    var colorScheme: ColorScheme { mode == .dark ? .dark : .light }

    var titleWeight: Font.Weight {
        switch style.fontWeight {
        case .regular: .regular
        case .medium: .medium
        case .semibold: .semibold
        }
    }

    var fontDesign: Font.Design {
        switch style.fontDesign {
        case .default: .default
        case .rounded: .rounded
        case .serif: .serif
        }
    }

    var hourHeight: CGFloat { CGFloat(metrics.hourHeight) }
    var titleFont: Font { .system(size: metrics.eventTitleSize, weight: titleWeight, design: fontDesign) }
    var detailFont: Font { .system(size: max(metrics.eventTitleSize - 1.5, 9), design: fontDesign) }
}

/// Resolves the theme from preferences + the system appearance and applies mode, accent and environment.
struct ThemedRoot: ViewModifier {
    @Environment(Preferences.self) private var prefs
    @Environment(\.colorScheme) private var systemScheme

    func body(content: Content) -> some View {
        let selection = SmokeTest.themeOverride ?? prefs.theme
        // With an explicit mode we force it; with auto we leave the window alone, so `systemScheme` stays the system's.
        let explicit = ThemeCatalog.bundled.theme(selection.themeId).forcedAppearance ?? ThemeMode(rawValue: selection.appearance)
        let resolved = ThemeCatalog.bundled.resolve(selection, system: systemScheme == .dark ? .dark : .light)
        content
            .environment(\.almanacTheme, resolved)
            .tint(resolved.accentColor)
            .preferredColorScheme(explicit.map { $0 == .dark ? .dark : .light })
    }
}

/// Paints an event block (time grid or month chip) in the theme's event style.
struct EventBlockFill: ViewModifier {
    @Environment(\.almanacTheme) private var theme
    let calendarHex: String
    var isFree = false
    var emphasized = false
    var radius: CGFloat?

    func body(content: Content) -> some View {
        let r = radius ?? CGFloat(theme.style.eventCornerRadius)
        // Free (non-blocking) events always render as a light tint so they read as "not busy".
        let style: EventBlockStyle = isFree ? .tinted : theme.style.eventStyle
        let look = EventBlockLook.look(style, tintOpacity: isFree ? theme.tintOpacity * 0.5 : theme.tintOpacity)
        let color = Color(hex: calendarHex)
        let shape = RoundedRectangle(cornerRadius: r)
        let opacity = emphasized && !look.fillIsBackground ? min(1, look.fillOpacity + 0.18) : look.fillOpacity
        let textColor: Color = look.textContrastsWithFill
            ? (HexColor.prefersWhiteText(on: calendarHex) ? .white : Color(hex: "#1C1C1E"))
            : theme.textPrimary
        content
            .foregroundStyle(textColor)
            .background(look.fillIsBackground ? AnyShapeStyle(theme.background) : AnyShapeStyle(color.opacity(opacity)), in: shape)
            .overlay(alignment: .leading) {
                if look.leadingBarWidth > 0 { Rectangle().fill(color).frame(width: look.leadingBarWidth) }
            }
            .clipShape(shape)
            .overlay(shape.strokeBorder(color, lineWidth: emphasized ? max(1, look.borderWidth) : look.borderWidth))
    }
}

extension View {
    func eventBlockFill(_ calendarHex: String, isFree: Bool = false, emphasized: Bool = false, radius: CGFloat? = nil) -> some View {
        modifier(EventBlockFill(calendarHex: calendarHex, isFree: isFree, emphasized: emphasized, radius: radius))
    }
}

/// The small leading dot `outlined` shows before a title; nothing for other styles.
struct EventStyleDot: View {
    @Environment(\.almanacTheme) private var theme
    let calendarHex: String
    var body: some View {
        if theme.style.eventStyle == .outlined {
            Circle().fill(Color(hex: calendarHex)).frame(width: 5, height: 5)
        }
    }
}
