import CryptoKit
import XCTest

final class ThemeTests: XCTestCase {
    private let fixtureSHA = "daac20fd825b90b7adea56955114d79061507818c3fd529c6bd3a9dc92df5a24"
    private var catalog: ThemeCatalog { ThemeCatalog.bundled }

    private func sha(_ data: Data) -> String { SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined() }

    // The test host must not read the repo directly (on an external volume that needs a privacy prompt),
    // so the bundled copy is checked against the pinned hash here, and the theme fixture comparison
    // checks that Sources/Almanac/Logic/themes.json and Sync/fixtures/themes.json both have that hash.
    func testBundledThemesMatchThePinnedSharedFixtureHash() throws {
        let bundled = try XCTUnwrap(Bundle(for: Self.self).url(forResource: "themes", withExtension: "json")
            ?? Bundle.allBundles.compactMap { $0.url(forResource: "themes", withExtension: "json") }.first)
        XCTAssertEqual(sha(try Data(contentsOf: bundled)), fixtureSHA)
    }

    func testPresetsAreTheSixSharedThemes() {
        XCTAssertEqual(catalog.themes.map(\.id), ["classic", "midnight", "paper", "ocean", "forest", "sunset"])
        XCTAssertEqual(Set(catalog.density.keys), ["compact", "regular", "comfortable"])
        XCTAssertEqual(catalog.theme("midnight").forcedAppearance, .dark)
        XCTAssertEqual(catalog.theme("paper").forcedAppearance, .light)
        XCTAssertEqual(catalog.theme("unknown").id, "classic")
    }

    func testEveryResolveCaseFromTheFixture() {
        XCTAssertFalse(catalog.resolveCases.isEmpty)
        for (i, c) in catalog.resolveCases.enumerated() {
            let r = catalog.resolve(c.selection, system: c.system)
            XCTAssertEqual(r.mode, c.expect.mode, "case \(i)")
            XCTAssertEqual(r.accent, c.expect.accent, "case \(i)")
            XCTAssertEqual(r.style.eventStyle, c.expect.eventStyle, "case \(i)")
            XCTAssertEqual(r.metrics.hourHeight, c.expect.hourHeight, "case \(i)")
        }
    }

    func testTodayHighlightFollowsTheAccentIncludingOverrides() {
        let classicDark = catalog.resolve(.default, system: .dark)
        XCTAssertEqual(classicDark.todayHighlight, "#0A84FF26")  // 0.15 * 255 = 38 = 0x26
        let custom = catalog.resolve(ThemeSelection(themeId: "classic", accentOverride: "#ff2d55", appearance: "light"), system: .dark)
        XCTAssertEqual(custom.todayHighlight, "#FF2D5514")      // 0.08 * 255 = 20 = 0x14
    }

    func testSelectionEncodesNullAccentAndSortedKeysForSync() throws {
        let e = JSONEncoder()
        e.outputFormatting = [.sortedKeys]
        XCTAssertEqual(String(decoding: try e.encode(ThemeSelection.default), as: UTF8.self),
                       #"{"accentOverride":null,"appearance":"auto","themeId":"classic"}"#)
        let back = try JSONDecoder().decode(ThemeSelection.self, from: Data(#"{"themeId":"ocean"}"#.utf8))
        XCTAssertEqual(back, ThemeSelection(themeId: "ocean", accentOverride: nil, appearance: "auto"))
        let withAccent = ThemeSelection(themeId: "paper", accentOverride: "#5E5CE6", appearance: "dark")
        XCTAssertEqual(try JSONDecoder().decode(ThemeSelection.self, from: e.encode(withAccent)), withAccent)
    }

    func testEventStyleLooks() {
        XCTAssertEqual(EventBlockLook.look(.filled, tintOpacity: 0.2),
                       .init(fillOpacity: 1, fillIsBackground: false, borderWidth: 0, leadingBarWidth: 0, showsDot: false, textContrastsWithFill: true))
        XCTAssertEqual(EventBlockLook.look(.tinted, tintOpacity: 0.22).fillOpacity, 0.22)
        XCTAssertEqual(EventBlockLook.look(.bar, tintOpacity: 0.2).leadingBarWidth, 3)
        let outlined = EventBlockLook.look(.outlined, tintOpacity: 0.2)
        XCTAssertTrue(outlined.fillIsBackground)
        XCTAssertEqual(outlined.borderWidth, 1)
        XCTAssertTrue(outlined.showsDot)
    }

    func testHexParsingAndValidation() {
        XCTAssertNil(HexColor.normalizedRGB("not-a-color"))
        XCTAssertNil(HexColor.normalizedRGB("#12345"))
        XCTAssertNil(HexColor.normalizedRGB("#FF2D5580"))  // overrides are RGB only
        XCTAssertNil(HexColor.normalizedRGB(nil))
        XCTAssertEqual(HexColor.normalizedRGB("#ff2d55"), "#FF2D55")
        let c = HexColor.components("#FFFFFF08")!
        XCTAssertEqual(c.a, 8.0 / 255, accuracy: 0.0001)
    }

    func testFilledTextContrast() {
        XCTAssertFalse(HexColor.prefersWhiteText(on: "#FFCC00"))  // yellow → dark text
        XCTAssertFalse(HexColor.prefersWhiteText(on: "#34C759"))  // light green → dark text
        XCTAssertTrue(HexColor.prefersWhiteText(on: "#5E5CE6"))   // indigo → white
        XCTAssertTrue(HexColor.prefersWhiteText(on: "#1C1C1E"))
    }
}
