using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace Almanac.App.Services;

/// <summary>UI-thread theme adapter; shared mutable brushes repaint existing controls without a restart.</summary>
public sealed class ThemeService : IDisposable
{
    public static ThemeService Current { get; } = new();
    private readonly ThemeState _state = new();
    private readonly Dictionary<string, SolidColorBrush> _brushes = new(StringComparer.Ordinal);
    private LocalDataStore? _store;
    private FrameworkElement? _root;
    private UISettings? _settings;
    public ResolvedTheme Resolved => _state.Resolved;
    public bool SystemIsDark => _state.SystemIsDark;
    public FontFamily CalendarFont => new(_state.CalendarFontName);
    public event EventHandler? Changed;

    private ThemeService() => UpdateBrushes();

    internal void Attach(LocalDataStore store, FrameworkElement root)
    {
        Dispose();
        _store = store;
        _root = root;
        _settings = new UISettings();
        _settings.ColorValuesChanged += SystemColorsChanged;
        store.Changed += StoreChanged;
        Refresh();
    }

    private void StoreChanged(object? sender, EventArgs args) => Refresh();
    private void SystemColorsChanged(UISettings sender, object args)
    {
        // Windows delivers this notification on a worker thread, not the XAML dispatcher.
        _root?.DispatcherQueue.TryEnqueue(() => { if (_store is not null) Refresh(); });
    }
    private void Refresh()
    {
        if (_store is null || _root is null || _settings is null) return;
        var background = _settings.GetColorValue(UIColorType.Background);
        var dark = new ThemeColor(background.R, background.G, background.B).RelativeLuminance < 0.5;
        var before = Resolved;
        var previousSystemMode = SystemIsDark;
        _state.Update(_store.ThemeSelection, dark);
        UpdateBrushes();
        Apply(_root);
        if (before != Resolved || previousSystemMode != SystemIsDark) Changed?.Invoke(this, EventArgs.Empty);
    }

    private static Windows.UI.Color Color(string hex)
    {
        var c = ThemeColor.Parse(hex);
        return Windows.UI.Color.FromArgb(c.A, c.R, c.G, c.B);
    }
    private void UpdateBrushes()
    {
        foreach (var (name, hex) in _state.Tokens)
        {
            if (_brushes.TryGetValue(name, out var brush)) brush.Color = Color(hex);
            else _brushes[name] = new SolidColorBrush(Color(hex));
        }
        var foreground = ThemeColor.Parse(Resolved.Accent).ContrastingText();
        if (_brushes.TryGetValue("accentText", out var text)) text.Color = Color(foreground);
        else _brushes["accentText"] = new SolidColorBrush(Color(foreground));
    }
    public SolidColorBrush Brush(string token) => _brushes.TryGetValue(token, out var brush)
        ? brush : throw new ArgumentException("Unknown Almanac theme token: " + token, nameof(token));

    public void Apply(FrameworkElement root)
    {
        root.RequestedTheme = Resolved.Mode == "dark" ? ElementTheme.Dark : ElementTheme.Light;
        SetResources(root.Resources);
        // Native control templates and separate popup roots consult application resources as well.
        if (Application.Current is { } app) SetResources(app.Resources);
    }
    private void SetResources(ResourceDictionary resources)
    {
        foreach (var (name, token) in ThemeControlResources.Tokens) TrySet(resources, name, Brush(token));
        foreach (var (token, brush) in _brushes) resources["Almanac" + char.ToUpperInvariant(token[0]) + token[1..] + "Brush"] = brush;
        foreach (var name in new[] { "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush",
            "AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush", "AccentTextFillColorTertiaryBrush",
            "SystemControlHighlightAccentBrush", "SystemControlForegroundAccentBrush", "SystemControlBackgroundAccentBrush",
            "TextControlBorderBrushFocused", "FocusStrokeColorOuterBrush", "ListViewItemSelectionIndicatorBrush" }) TrySet(resources, name, Brush("accent"));
        foreach (var name in new[] { "TextOnAccentFillColorPrimaryBrush", "TextOnAccentFillColorSecondaryBrush" }) TrySet(resources, name, Brush("accentText"));
        TrySet(resources, "TextFillColorPrimaryBrush", Brush("textPrimary"));
        TrySet(resources, "TextFillColorSecondaryBrush", Brush("textSecondary"));
        TrySet(resources, "ControlStrokeColorDefaultBrush", Brush("gridLine"));
        TrySet(resources, "LayerFillColorDefaultBrush", Brush("surface"));
        TrySet(resources, "SolidBackgroundFillColorBaseBrush", Brush("background"));
        TrySet(resources, "SystemAccentColor", Color(Resolved.Accent));
        foreach (var suffix in new[] { "Light1", "Light2", "Light3", "Dark1", "Dark2", "Dark3" }) TrySet(resources, "SystemAccentColor" + suffix, Color(Resolved.Accent));
    }
    /// <summary>Keys WinUI refused (logged once). A refused system key must never take down startup.</summary>
    public static IReadOnlyCollection<string> RejectedResourceKeys => _rejected;
    private static readonly HashSet<string> _rejected = new(StringComparer.Ordinal);
    private static void TrySet(ResourceDictionary resources, string key, object value)
    {
        if (_rejected.Contains(key)) return;
        try { resources[key] = value; }
        catch (System.Runtime.InteropServices.COMException e)
        {
            _rejected.Add(key);
            App.Log($"Theme resource '{key}' rejected (0x{e.HResult:X8}); skipped", null);
        }
    }
    public void Dispose()
    {
        if (_store is not null) _store.Changed -= StoreChanged;
        if (_settings is not null) _settings.ColorValuesChanged -= SystemColorsChanged;
        _store = null;
        _root = null;
        _settings = null;
    }
}
