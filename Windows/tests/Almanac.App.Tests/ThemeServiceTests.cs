using Almanac.App.Services;
using Almanac.Core;

namespace Almanac.Core.Tests;

public sealed class ThemeServiceTests
{
    [Fact]
    public void NativeControlAliasesUseStableAccentAndContrastBrushes()
    {
        Assert.Equal("accent", ThemeControlResources.Tokens["AccentButtonBackground"]);
        Assert.Equal("accentText", ThemeControlResources.Tokens["AccentButtonForeground"]);
        Assert.Equal("accent", ThemeControlResources.Tokens["CheckBoxCheckBackgroundFillChecked"]);
        Assert.Equal("accent", ThemeControlResources.Tokens["ToggleButtonBackgroundChecked"]);
        Assert.Equal("accent", ThemeControlResources.Tokens["HyperlinkForeground"]);
        Assert.Equal("accent", ThemeControlResources.Tokens["CalendarViewTodayBackground"]);
        Assert.DoesNotContain(ThemeControlResources.Tokens.Keys, name => name.Contains("Disabled"));
    }

    [Theory]
    [InlineData("classic", "auto", false, "light")]
    [InlineData("classic", "auto", true, "dark")]
    [InlineData("midnight", "light", false, "dark")]
    [InlineData("paper", "dark", true, "light")]
    [InlineData("ocean", "light", true, "light")]
    public void ServiceStateResolvesMode(string id, string appearance, bool systemDark, string expected)
    {
        var state = new ThemeState();
        state.Update(new(id, null, appearance), systemDark);
        Assert.Equal(expected, state.Resolved.Mode);
    }

    [Fact]
    public void AutoReactsToSystemAndForcedThemeDoesNotLoseSystemMode()
    {
        var state = new ThemeState();
        var notifications = 0;
        state.Changed += (_, _) => notifications++;
        state.Update(new("midnight"), false);
        Assert.False(state.SystemIsDark);
        state.Update(new("classic"), false);
        Assert.Equal("light", state.Resolved.Mode);
        state.Update(new("classic"), true);
        Assert.Equal("dark", state.Resolved.Mode);
        state.Update(new("classic"), true);
        Assert.Equal(3, notifications);
    }

    [Theory]
    [InlineData("classic", "Segoe UI Variable")]
    [InlineData("paper", "Georgia")]
    [InlineData("midnight", "Segoe UI Variable")]
    public void CalendarFontUsesPlatformFallback(string id, string font)
    {
        var state = new ThemeState();
        state.Update(new(id), false);
        Assert.Equal(font, state.CalendarFontName);
    }

    [Fact]
    public void EveryPaintTokenComesFromResolvedThemeAndAccentUpdatesToday()
    {
        var state = new ThemeState();
        state.Update(new("ocean", "#ff2d55"), true);
        Assert.Equal(11, state.Tokens.Count);
        Assert.Equal("#FF2D55", state.Tokens["accent"]);
        Assert.Equal(state.Resolved.TodayHighlight, state.Tokens["todayHighlight"]);
        Assert.Equal(state.Resolved.Palette.Background, state.Tokens["background"]);
        foreach (var value in state.Tokens.Values) Assert.True(ThemeColor.TryParse(value, out _));
    }
}
