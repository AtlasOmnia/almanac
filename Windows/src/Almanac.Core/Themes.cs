using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Almanac.Core;

/// <summary>The raw selection is preserved across sync; resolution supplies safe display fallbacks.</summary>
public sealed record ThemeSelection(string ThemeId = "classic",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? AccentOverride = null,
    string Appearance = "auto");

public sealed record ThemeDensity(double HourHeight, double EventTitleSize, double RowSpacing);
public sealed record ThemeTintOpacity(double Light, double Dark);
public sealed record ThemeStyle(string EventStyle, double EventCornerRadius, ThemeTintOpacity EventTintOpacity,
    string FontWeight, string FontDesign, string Density);
public sealed record ThemePalette(string Accent, string Background, string Surface, string SurfaceAlt,
    string GridLine, string TextPrimary, string TextSecondary, double TodayAlpha,
    string WeekendShade, string OffHoursShade, string NowLine);
public sealed record ThemeDefinition(string Id, string Name, string? ForcedAppearance,
    ThemeStyle Style, ThemePalette Light, ThemePalette Dark);
public sealed record ResolvedTheme(ThemeDefinition Definition, string Mode, ThemePalette Palette,
    string Accent, string TodayHighlight, ThemeStyle Style, ThemeDensity Density);

/// <summary>The byte-exact shared fixture is embedded, not replicated as platform-specific constants.</summary>
public sealed class ThemeCatalog
{
    public const string ResourceName = "Almanac.Core.Themes.themes.json";
    public const string ResourceSha256 = "daac20fd825b90b7adea56955114d79061507818c3fd529c6bd3a9dc92df5a24";
    public static ThemeCatalog Default { get; } = Load();
    public int Version { get; }
    public IReadOnlyList<ThemeDefinition> Themes { get; }
    public IReadOnlyDictionary<string, ThemeDensity> Density { get; }

    private ThemeCatalog(int version, ThemeDefinition[] themes, Dictionary<string, ThemeDensity> density)
    {
        Version = version;
        Themes = Array.AsReadOnly(themes);
        Density = new ReadOnlyDictionary<string, ThemeDensity>(density);
    }

    public ThemeDefinition Find(string? id) => Themes.FirstOrDefault(t => t.Id == id)
        ?? Themes.First(t => t.Id == "classic");

    public static Stream OpenResource() => typeof(ThemeCatalog).Assembly.GetManifestResourceStream(ResourceName)
        ?? throw new InvalidDataException("Missing shared themes resource.");

    private static ThemeCatalog Load()
    {
        using var stream = OpenResource();
        var fixture = JsonSerializer.Deserialize<CatalogFile>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("Invalid themes resource.");
        return new(fixture.Version, fixture.Themes, fixture.Density);
    }

    private sealed record CatalogFile(int Version, Dictionary<string, ThemeDensity> Density, ThemeDefinition[] Themes);
}

public static class ThemeResolver
{
    public static ResolvedTheme Resolve(ThemeSelection selection, bool systemIsDark)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var catalog = ThemeCatalog.Default;
        var definition = catalog.Find(selection.ThemeId);
        var mode = definition.ForcedAppearance ?? (selection.Appearance is "light" or "dark"
            ? selection.Appearance : systemIsDark ? "dark" : "light");
        var palette = mode == "dark" ? definition.Dark : definition.Light;
        var accent = ThemeColor.IsRgbHex(selection.AccentOverride)
            ? selection.AccentOverride!.ToUpperInvariant() : palette.Accent;
        var today = ThemeColor.Parse(accent).WithAlpha(palette.TodayAlpha).ToHex(includeAlpha: true);
        return new(definition, mode, palette, accent, today, definition.Style, catalog.Density[definition.Style.Density]);
    }
}

/// <summary>Platform-independent sRGB; hex alpha is LAST (RGBA), never Windows ARGB.</summary>
public readonly record struct ThemeColor(byte R, byte G, byte B, byte A = 255)
{
    public static bool IsRgbHex(string? value) => value is { Length: 7 } && IsHex(value);
    private static bool IsHex(string value) => value[0] == '#' && value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    public static ThemeColor Parse(string value) => TryParse(value, out var color)
        ? color : throw new FormatException("Expected #RRGGBB or #RRGGBBAA (alpha last).");

    public static bool TryParse(string? value, out ThemeColor color)
    {
        color = default;
        if (value is null || (value.Length != 7 && value.Length != 9) || !IsHex(value)) return false;
        byte Component(int start) => byte.Parse(value.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        color = new(Component(1), Component(3), Component(5), value.Length == 9 ? Component(7) : (byte)255);
        return true;
    }

    /// <summary>Non-opaque colors retain alpha even when includeAlpha is false.</summary>
    public string ToHex(bool includeAlpha = false) => $"#{R:X2}{G:X2}{B:X2}" + (includeAlpha || A != 255 ? $"{A:X2}" : "");
    private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 255), MidpointRounding.AwayFromZero);
    public ThemeColor WithAlpha(double alpha)
    {
        if (!double.IsFinite(alpha)) throw new ArgumentOutOfRangeException(nameof(alpha));
        return this with { A = ToByte(Math.Clamp(alpha, 0, 1) * 255) };
    }

    /// <summary>Source-over composition in sRGB, including a possibly transparent backdrop.</summary>
    public ThemeColor CompositeOver(ThemeColor background) => CompositeOver(background, A / 255d);

    /// <summary>Use unquantized opacity for theme tints, rounding only the resulting channels.</summary>
    public ThemeColor CompositeOver(ThemeColor background, double opacity)
    {
        if (!double.IsFinite(opacity)) throw new ArgumentOutOfRangeException(nameof(opacity));
        var sourceAlpha = Math.Clamp(opacity, 0, 1);
        var backgroundAlpha = background.A / 255d;
        var alpha = sourceAlpha + backgroundAlpha * (1 - sourceAlpha);
        if (alpha == 0) return new(0, 0, 0, 0);
        byte Blend(byte source, byte back) => ToByte((source * sourceAlpha + back * backgroundAlpha * (1 - sourceAlpha)) / alpha);
        return new(Blend(R, background.R), Blend(G, background.G), Blend(B, background.B), ToByte(alpha * 255));
    }

    /// <summary>WCAG relative luminance of the RGB channels; composite transparent colors first.</summary>
    public double RelativeLuminance
    {
        get
        {
            static double Linear(byte channel)
            {
                var c = channel / 255d;
                return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Linear(R) + 0.7152 * Linear(G) + 0.0722 * Linear(B);
        }
    }

    public double ContrastRatio(ThemeColor other)
    {
        var a = RelativeLuminance;
        var b = other.RelativeLuminance;
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    public string ContrastingText()
    {
        var white = Parse("#FFFFFF");
        var nearBlack = Parse("#1C1C1E");
        return ContrastRatio(white) >= ContrastRatio(nearBlack) ? white.ToHex() : nearBlack.ToHex();
    }
}

public sealed record EventStyle(string Fill, string Border, string Text, double BorderWidth,
    double LeadingBarWidth, bool ShowDot, bool Dashed, double CornerRadius, double TitleSize, string TitleWeight);

public static class EventStyleMapper
{
    /// <summary>Border also carries the leading bar/dot color. Travel always has a dashed 1pt outline.</summary>
    public static EventStyle Map(ResolvedTheme resolved, string calendarColor, bool travel = false)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        var color = ThemeColor.Parse(calendarColor) with { A = 255 };
        var style = resolved.Style;
        var background = ThemeColor.Parse(resolved.Palette.Background);
        var fill = style.EventStyle switch
        {
            "filled" => color.ToHex(),
            "outlined" => background.ToHex(),
            _ => color.CompositeOver(background, resolved.Mode == "dark" ? style.EventTintOpacity.Dark : style.EventTintOpacity.Light).ToHex()
        };
        var text = style.EventStyle == "filled" ? color.ContrastingText() : resolved.Palette.TextPrimary;
        return new(fill, color.ToHex(), text, travel || style.EventStyle == "outlined" ? 1 : 0,
            style.EventStyle == "bar" ? 3 : 0, style.EventStyle == "outlined", travel,
            style.EventCornerRadius, resolved.Density.EventTitleSize, style.FontWeight);
    }
}
