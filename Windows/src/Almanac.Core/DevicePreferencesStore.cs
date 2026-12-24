using System.Text.Json;

namespace Almanac.Core;

/// <summary>Per-device view choices. Never part of a sync record or shared preferences.</summary>
public sealed record DevicePreferences
{
    public string LastViewMode { get; init; } = "Week";
    public int DaysCount { get; init; } = DaysRange.DefaultCount;
    public bool ShowCalendarReminders { get; init; } = true;

    public static string NormalizeMode(string? mode) => mode is "Day" or "Week" or "Month" or "Year" or "Days" or "List" ? mode : "Week";
    public DevicePreferences Normalize() => this with
    {
        LastViewMode = NormalizeMode(LastViewMode),
        DaysCount = DaysRange.ClampCount(DaysCount)
    };
}

/// <summary>
/// Explicit-root, atomic local preference storage. A null root or demo mode is memory-only:
/// neither reads nor writes files, even when a real device root was supplied.
/// </summary>
public sealed class DevicePreferencesStore
{
    public const string FileName = "device-preferences.json";
    private readonly string? _path;
    private readonly bool _loadFailed;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public DevicePreferences Current { get; private set; } = new();
    public string? LastError { get; private set; }

    public DevicePreferencesStore(string? root = null, bool demo = false)
    {
        if (demo || root is null) return;
        _path = Path.Combine(Path.GetFullPath(root), FileName);
        try
        {
            if (File.Exists(_path))
                Current = (JsonSerializer.Deserialize<DevicePreferences>(File.ReadAllBytes(_path), Options)
                    ?? throw new InvalidDataException("Device preferences cannot be null.")).Normalize();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            _loadFailed = true;
            LastError = "Device preferences could not be loaded; the original file is protected: " + e.Message;
        }
    }

    public bool Save(DevicePreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (_loadFailed) return false;
        var normalized = preferences.Normalize();
        string? temporary = null;
        try
        {
            if (_path is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(normalized, Options));
                File.Move(temporary, _path, overwrite: true);
            }
            Current = normalized;
            LastError = null;
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            LastError = "Device preferences could not be saved: " + e.Message;
            return false;
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
