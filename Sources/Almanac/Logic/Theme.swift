import Foundation

// Platform-neutral themes. Spec: DEVELOPMENT.md; data: themes.json (byte-identical copy of Sync/fixtures/themes.json).

enum EventBlockStyle: String, Codable, CaseIterable { case filled, tinted, bar, outlined }
enum ThemeFontWeight: String, Codable { case regular, medium, semibold }
enum ThemeFontDesign: String, Codable { case `default`, rounded, serif }
enum ThemeMode: String, Codable { case light, dark }

/// Appearance preference saved on this Mac.
struct ThemeSelection: Codable, Equatable {
    var themeId: String
    var accentOverride: String?
    var appearance: String  // "auto" | "light" | "dark"

    static let `default` = ThemeSelection(themeId: "classic", accentOverride: nil, appearance: "auto")

    init(themeId: String, accentOverride: String?, appearance: String) {
        self.themeId = themeId
        self.accentOverride = accentOverride
        self.appearance = appearance
    }

    enum CodingKeys: String, CodingKey { case themeId, accentOverride, appearance }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        themeId = try c.decodeIfPresent(String.self, forKey: .themeId) ?? "classic"
        accentOverride = try c.decodeIfPresent(String.self, forKey: .accentOverride)
        appearance = try c.decodeIfPresent(String.self, forKey: .appearance) ?? "auto"
    }

    /// `accentOverride` is written as JSON null when unset (THEMES.md), not omitted.
    func encode(to encoder: Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(themeId, forKey: .themeId)
        try c.encode(accentOverride, forKey: .accentOverride)
        try c.encode(appearance, forKey: .appearance)
    }
}

struct ThemePalette: Codable, Equatable {
    var accent, background, surface, surfaceAlt, gridLine, textPrimary, textSecondary: String
    var todayAlpha: Double
    var weekendShade, offHoursShade, nowLine: String
}

struct ThemeTintOpacity: Codable, Equatable { var light: Double; var dark: Double }

struct ThemeStyle: Codable, Equatable {
    var eventStyle: EventBlockStyle
    var eventCornerRadius: Double
    var eventTintOpacity: ThemeTintOpacity
    var fontWeight: ThemeFontWeight
    var fontDesign: ThemeFontDesign
    var density: String
}

struct DensityMetrics: Codable, Equatable { var hourHeight: Double; var eventTitleSize: Double; var rowSpacing: Double }

struct ThemeDefinition: Codable, Equatable, Identifiable {
    var id: String
    var name: String
    var forcedAppearance: ThemeMode?
    var style: ThemeStyle
    var light: ThemePalette
    var dark: ThemePalette
}

struct ThemeResolveCase: Codable {
    struct Expect: Codable { var mode: ThemeMode; var accent: String; var eventStyle: EventBlockStyle; var hourHeight: Double }
    var selection: ThemeSelection
    var system: ThemeMode
    var expect: Expect
}

struct ThemeCatalog: Codable {
    var version: Int
    var density: [String: DensityMetrics]
    var themes: [ThemeDefinition]
    var resolveCases: [ThemeResolveCase]

    private final class BundleToken {}

    /// The bundled catalog (app bundle, or the test bundle when run from tests).
    static let bundled: ThemeCatalog = {
        guard let url = Bundle(for: BundleToken.self).url(forResource: "themes", withExtension: "json"),
              let data = try? Data(contentsOf: url),
              let catalog = try? JSONDecoder().decode(ThemeCatalog.self, from: data) else {
            fatalError("themes.json missing or invalid in the bundle")
        }
        return catalog
    }()

    func theme(_ id: String) -> ThemeDefinition {
        themes.first { $0.id == id } ?? themes.first { $0.id == "classic" } ?? themes[0]
    }

    func resolve(_ selection: ThemeSelection, system: ThemeMode) -> ResolvedTheme {
        let theme = theme(selection.themeId)
        let mode: ThemeMode
        if let forced = theme.forcedAppearance {
            mode = forced
        } else if let picked = ThemeMode(rawValue: selection.appearance) {
            mode = picked
        } else {
            mode = system
        }
        let palette = mode == .light ? theme.light : theme.dark
        let accent = HexColor.normalizedRGB(selection.accentOverride) ?? palette.accent.uppercased()
        let metrics = density[theme.style.density] ?? density["regular"] ?? DensityMetrics(hourHeight: 52, eventTitleSize: 12, rowSpacing: 4)
        return ResolvedTheme(id: theme.id, name: theme.name, mode: mode, palette: palette, accent: accent,
                             todayHighlight: HexColor.withAlpha(accent, palette.todayAlpha), style: theme.style, metrics: metrics,
                             isForced: theme.forcedAppearance != nil)
    }
}

struct ResolvedTheme: Equatable {
    var id: String
    var name: String
    var mode: ThemeMode
    var palette: ThemePalette
    var accent: String
    var todayHighlight: String
    var style: ThemeStyle
    var metrics: DensityMetrics
    var isForced: Bool

    var tintOpacity: Double { mode == .light ? style.eventTintOpacity.light : style.eventTintOpacity.dark }
}

/// How an event block is painted for a given style (THEMES.md "Event blocks").
struct EventBlockLook: Equatable {
    var fillOpacity: Double         // calendar color opacity; ignored when fillIsBackground
    var fillIsBackground: Bool
    var borderWidth: Double
    var leadingBarWidth: Double
    var showsDot: Bool
    var textContrastsWithFill: Bool // filled: white/near-black by contrast; others: textPrimary

    static func look(_ style: EventBlockStyle, tintOpacity: Double) -> EventBlockLook {
        switch style {
        case .filled:   return .init(fillOpacity: 1, fillIsBackground: false, borderWidth: 0, leadingBarWidth: 0, showsDot: false, textContrastsWithFill: true)
        case .tinted:   return .init(fillOpacity: tintOpacity, fillIsBackground: false, borderWidth: 0, leadingBarWidth: 0, showsDot: false, textContrastsWithFill: false)
        case .bar:      return .init(fillOpacity: tintOpacity, fillIsBackground: false, borderWidth: 0, leadingBarWidth: 3, showsDot: false, textContrastsWithFill: false)
        case .outlined: return .init(fillOpacity: 0, fillIsBackground: true, borderWidth: 1, leadingBarWidth: 0, showsDot: true, textContrastsWithFill: false)
        }
    }
}

enum HexColor {
    /// `#RRGGBB` or `#RRGGBBAA` → components 0...1.
    static func components(_ hex: String) -> (r: Double, g: Double, b: Double, a: Double)? {
        var s = hex.trimmingCharacters(in: .whitespaces)
        guard s.hasPrefix("#") else { return nil }
        s.removeFirst()
        guard s.count == 6 || s.count == 8, let v = UInt64(s, radix: 16) else { return nil }
        if s.count == 6 {
            return (Double((v >> 16) & 0xFF) / 255, Double((v >> 8) & 0xFF) / 255, Double(v & 0xFF) / 255, 1)
        }
        return (Double((v >> 24) & 0xFF) / 255, Double((v >> 16) & 0xFF) / 255, Double((v >> 8) & 0xFF) / 255, Double(v & 0xFF) / 255)
    }

    /// A valid `#RRGGBB` override, uppercased; anything else → nil (ignored, not an error).
    static func normalizedRGB(_ hex: String?) -> String? {
        guard let hex, hex.count == 7, hex.hasPrefix("#"), components(hex) != nil else { return nil }
        return hex.uppercased()
    }

    static func withAlpha(_ rgb: String, _ alpha: Double) -> String {
        let byte = Int((min(max(alpha, 0), 1) * 255).rounded())
        return String(rgb.prefix(7)).uppercased() + String(format: "%02X", byte)
    }

    /// WCAG relative luminance of the RGB part.
    static func luminance(_ hex: String) -> Double {
        guard let c = components(hex) else { return 0 }
        func lin(_ v: Double) -> Double { v <= 0.03928 ? v / 12.92 : pow((v + 0.055) / 1.055, 2.4) }
        return 0.2126 * lin(c.r) + 0.7152 * lin(c.g) + 0.0722 * lin(c.b)
    }

    /// For `filled` blocks: true → use white text, false → near-black (#1C1C1E), whichever contrasts more.
    static func prefersWhiteText(on fill: String) -> Bool {
        let l = luminance(fill)
        let dark = luminance("#1C1C1E")
        return 1.05 / (l + 0.05) >= (l + 0.05) / (dark + 0.05)
    }
}
