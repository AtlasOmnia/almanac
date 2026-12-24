using System.Security.Cryptography;
using System.Text.Json;
using Almanac.Core;

namespace Almanac.Core.Tests;

public class ThemeTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static JsonDocument Fixture() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "themes.json")));

    private static void AssertFieldsEqual(JsonElement expected, JsonElement actual)
    {
        Assert.Equal(expected.ValueKind, actual.ValueKind);
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                Assert.Equal(expected.EnumerateObject().Select(p => p.Name).Order(), actual.EnumerateObject().Select(p => p.Name).Order());
                foreach (var property in expected.EnumerateObject()) AssertFieldsEqual(property.Value, actual.GetProperty(property.Name));
                break;
            case JsonValueKind.Array:
                Assert.Equal(expected.GetArrayLength(), actual.GetArrayLength());
                for (var i = 0; i < expected.GetArrayLength(); i++) AssertFieldsEqual(expected[i], actual[i]);
                break;
            case JsonValueKind.Number: Assert.Equal(expected.GetDecimal(), actual.GetDecimal()); break;
            default: Assert.Equal(expected.GetRawText(), actual.GetRawText()); break;
        }
    }

    [Fact]
    public void ResourceIsByteExactSharedFixtureAndEveryPresetAndDensityFieldMatches()
    {
        using var stream = ThemeCatalog.OpenResource();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var bytes = memory.ToArray();
        Assert.Equal("daac20fd825b90b7adea56955114d79061507818c3fd529c6bd3a9dc92df5a24", Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        Assert.Equal(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "themes.json")), bytes);
        using var fixture = Fixture();
        var catalog = ThemeCatalog.Default;
        Assert.Equal(1, catalog.Version);
        Assert.Equal(new[] { "classic", "midnight", "paper", "ocean", "forest", "sunset" }, catalog.Themes.Select(t => t.Id));
        // Semantic comparison includes null forcedAppearance and every field, regardless of numeric formatting.
        AssertFieldsEqual(fixture.RootElement.GetProperty("themes"), JsonSerializer.SerializeToElement(catalog.Themes, Json));
        AssertFieldsEqual(fixture.RootElement.GetProperty("density"), JsonSerializer.SerializeToElement(catalog.Density, Json));
        foreach (var element in fixture.RootElement.GetProperty("themes").EnumerateArray())
            Assert.Equal(element.Deserialize<ThemeDefinition>(Json), catalog.Find(element.GetProperty("id").GetString()));
    }

    [Fact]
    public void EverySharedResolveCasePasses()
    {
        using var fixture = Fixture();
        var cases = fixture.RootElement.GetProperty("resolveCases").EnumerateArray().ToArray();
        Assert.Equal(6, cases.Length);
        foreach (var test in cases)
        {
            var selection = test.GetProperty("selection").Deserialize<ThemeSelection>(Json)!;
            var result = ThemeResolver.Resolve(selection, test.GetProperty("system").GetString() == "dark");
            var expected = test.GetProperty("expect");
            Assert.Equal(expected.GetProperty("mode").GetString(), result.Mode);
            Assert.Equal(expected.GetProperty("accent").GetString(), result.Accent);
            Assert.Equal(expected.GetProperty("eventStyle").GetString(), result.Style.EventStyle);
            Assert.Equal(expected.GetProperty("hourHeight").GetDouble(), result.Density.HourHeight);
        }
    }

    [Theory]
    [InlineData("classic", "auto", true, "dark")]
    [InlineData("classic", "light", true, "light")]
    [InlineData("classic", "dark", false, "dark")]
    [InlineData("classic", "invalid", true, "dark")]
    [InlineData("paper", "dark", true, "light")]
    [InlineData("midnight", "light", false, "dark")]
    [InlineData("missing", "auto", false, "light")]
    public void ResolutionHonorsForcedExplicitSystemAndFallbackModes(string id, string appearance, bool systemDark, string mode)
    {
        var theme = ThemeResolver.Resolve(new(id, "#ab12ef", appearance), systemDark);
        Assert.Equal(mode, theme.Mode);
        Assert.Equal("#AB12EF", theme.Accent);
        Assert.Equal(mode == "dark" ? theme.Definition.Dark : theme.Definition.Light, theme.Palette);
        Assert.Equal(ThemeColor.Parse("#AB12EF").WithAlpha(theme.Palette.TodayAlpha).ToHex(true), theme.TodayHighlight);
        Assert.Equal(theme.Definition.Style, theme.Style);
        Assert.Equal(ThemeCatalog.Default.Density[theme.Style.Density], theme.Density);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#ABC")]
    [InlineData("#12345678")]
    [InlineData("123456")]
    [InlineData("#12345G")]
    [InlineData(" #123456")]
    public void InvalidAccentIsIgnoredWithoutMutatingSelection(string? accent)
    {
        var selection = new ThemeSelection("ocean", accent);
        var theme = ThemeResolver.Resolve(selection, false);
        Assert.Equal("#0E7C9B", theme.Accent);
        Assert.Equal(accent, selection.AccentOverride);
    }

    [Fact]
    public void TodayAlphaIsLastAndCustomAccentRecolorsHighlight()
    {
        Assert.Equal("#007AFF14", ThemeResolver.Resolve(new(), false).TodayHighlight);
        Assert.Equal("#FF2D5526", ThemeResolver.Resolve(new("classic", "#ff2d55"), true).TodayHighlight);
    }

    [Theory]
    [InlineData("#1234aB", 18, 52, 171, 255, "#1234AB")]
    [InlineData("#1234aB80", 18, 52, 171, 128, "#1234AB80")]
    [InlineData("#00000000", 0, 0, 0, 0, "#00000000")]
    [InlineData("#ffFFffff", 255, 255, 255, 255, "#FFFFFF")]
    public void ParsesRgbAndRgbaAlphaLastAndNormalizes(string hex, int r, int g, int b, int a, string canonical)
    {
        var color = ThemeColor.Parse(hex);
        Assert.Equal(r, color.R);
        Assert.Equal(g, color.G);
        Assert.Equal(b, color.B);
        Assert.Equal(a, color.A);
        Assert.Equal(canonical, color.ToHex());
        Assert.Equal(9, color.ToHex(true).Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#123")]
    [InlineData("123456")]
    [InlineData("#XYZXYZ")]
    [InlineData("#1234567")]
    [InlineData("#123456789")]
    [InlineData(" #FFFFFF")]
    public void RejectsMalformedColors(string? hex)
    {
        Assert.False(ThemeColor.TryParse(hex, out _));
        Assert.Throws<FormatException>(() => ThemeColor.Parse(hex!));
    }

    [Fact]
    public void AlphaCompositionAndWcagContrastArePlatformIndependent()
    {
        var black = ThemeColor.Parse("#000000");
        var white = ThemeColor.Parse("#FFFFFF");
        Assert.Equal(0, black.RelativeLuminance);
        Assert.Equal(1, white.RelativeLuminance, 12);
        Assert.Equal(21, white.ContrastRatio(black), 12);
        Assert.Equal(white.ContrastRatio(black), black.ContrastRatio(white));
        Assert.Equal("#FFFFFF", black.ContrastingText());
        Assert.Equal("#1C1C1E", white.ContrastingText());
        Assert.Equal("#808080", black.CompositeOver(white, 0.5).ToHex());
        Assert.Equal("#00000000", new ThemeColor(255, 0, 0, 0).CompositeOver(new(0, 255, 0, 0)).ToHex());
        Assert.Equal("#FF000080", new ThemeColor(255, 0, 0, 128).CompositeOver(new(0, 255, 0, 0)).ToHex());
        Assert.Throws<ArgumentOutOfRangeException>(() => black.WithAlpha(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => black.CompositeOver(white, double.PositiveInfinity));
    }

    [Theory]
    [InlineData("classic", false, "#FFCCCC", 0, 3, false, "#1C1C1E", 6, 12, "semibold")]
    [InlineData("classic", true, "#601415", 0, 3, false, "#F2F2F7", 6, 12, "semibold")]
    [InlineData("midnight", false, "#FF0000", 0, 0, false, "#1C1C1E", 8, 12, "medium")]
    [InlineData("paper", true, "#FBF7EF", 1, 0, true, "#2B2620", 3, 13, "regular")]
    [InlineData("ocean", false, "#F9C4C5", 0, 0, false, "#0F2A33", 10, 12, "medium")]
    [InlineData("ocean", true, "#5A1216", 0, 0, false, "#E3F2F6", 10, 12, "medium")]
    [InlineData("forest", false, "#F9CDCA", 0, 3, false, "#1E2A1F", 4, 11, "regular")]
    [InlineData("sunset", false, "#FF0000", 0, 0, false, "#1C1C1E", 12, 13, "semibold")]
    public void EventMappingUsesFillBorderTextAndTypography(string id, bool dark, string fill, double border, double bar,
        bool dot, string text, double radius, double size, string weight)
    {
        var result = EventStyleMapper.Map(ThemeResolver.Resolve(new(id), dark), "#ff0000");
        Assert.Equal(fill, result.Fill);
        Assert.Equal("#FF0000", result.Border);
        Assert.Equal(border, result.BorderWidth);
        Assert.Equal(bar, result.LeadingBarWidth);
        Assert.Equal(dot, result.ShowDot);
        Assert.Equal(text, result.Text);
        Assert.Equal(radius, result.CornerRadius);
        Assert.Equal(size, result.TitleSize);
        Assert.Equal(weight, result.TitleWeight);
        Assert.False(result.Dashed);
    }

    [Fact]
    public void EveryThemeBothModesKeepsDashedTravelOutlineAndIgnoresAccentForEventColor()
    {
        foreach (var definition in ThemeCatalog.Default.Themes)
        foreach (var dark in new[] { false, true })
        {
            var theme = ThemeResolver.Resolve(new(definition.Id, "#ABCDEF"), dark);
            var normal = EventStyleMapper.Map(theme, "#123456");
            var travel = EventStyleMapper.Map(theme, "#123456", true);
            Assert.Equal(normal with { Dashed = true, BorderWidth = 1 }, travel);
            Assert.Equal("#123456", travel.Border);
        }
    }

    [Theory]
    [InlineData("#000000", "#FFFFFF")]
    [InlineData("#FFFFFF", "#1C1C1E")]
    [InlineData("#0000FF", "#FFFFFF")]
    [InlineData("#FFFF00", "#1C1C1E")]
    public void FilledEventChoosesHigherContrastText(string color, string expected)
    {
        var theme = ThemeResolver.Resolve(new("sunset"), false);
        var result = EventStyleMapper.Map(theme, color);
        Assert.Equal(color, result.Fill);
        Assert.Equal(expected, result.Text);
        Assert.Equal(0, result.BorderWidth);
        var fill = ThemeColor.Parse(result.Fill);
        var text = ThemeColor.Parse(result.Text);
        var alternative = ThemeColor.Parse(expected == "#FFFFFF" ? "#1C1C1E" : "#FFFFFF");
        Assert.True(fill.ContrastRatio(text) >= fill.ContrastRatio(alternative));
    }
}
