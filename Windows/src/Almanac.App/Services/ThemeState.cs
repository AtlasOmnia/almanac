using Almanac.Core;

namespace Almanac.App.Services;

/// <summary>Headless state behind the WinUI adapter. System mode stays independent of forced themes.</summary>
public sealed class ThemeState
{
    private ThemeSelection _selection = new();
    public bool SystemIsDark { get; private set; }
    public ResolvedTheme Resolved { get; private set; } = ThemeResolver.Resolve(new(), false);
    public event EventHandler? Changed;

    public void Update(ThemeSelection selection, bool systemIsDark)
    {
        if (_selection == selection && SystemIsDark == systemIsDark) return;
        _selection = selection;
        SystemIsDark = systemIsDark;
        Resolved = ThemeResolver.Resolve(selection, systemIsDark);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public string CalendarFontName => Resolved.Style.FontDesign == "serif" ? "Georgia" : "Segoe UI Variable";
    public IReadOnlyDictionary<string, string> Tokens => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["accent"] = Resolved.Accent,
        ["background"] = Resolved.Palette.Background,
        ["surface"] = Resolved.Palette.Surface,
        ["surfaceAlt"] = Resolved.Palette.SurfaceAlt,
        ["gridLine"] = Resolved.Palette.GridLine,
        ["textPrimary"] = Resolved.Palette.TextPrimary,
        ["textSecondary"] = Resolved.Palette.TextSecondary,
        ["todayHighlight"] = Resolved.TodayHighlight,
        ["weekendShade"] = Resolved.Palette.WeekendShade,
        ["offHoursShade"] = Resolved.Palette.OffHoursShade,
        ["nowLine"] = Resolved.Palette.NowLine
    };
}
