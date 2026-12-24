using System.Text.Json;

namespace Almanac.App.Services;

/// <summary>Same-directory durable temp + atomic replacement; keeps exactly one previous copy.</summary>
internal static class AtomicFile
{
    public static void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak", ignoreMetadataErrors: false);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static T? ReadJson<T>(string path, JsonSerializerOptions options, Action<string> warning)
    {
        if (!File.Exists(path) && !File.Exists(path + ".bak")) return default;
        try { return Read<T>(path, options); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            if (File.Exists(path + ".bak"))
            {
                try
                {
                    var recovered = Read<T>(path + ".bak", options);
                    warning($"Recovered {Path.GetFileName(path)} from backup; primary could not be loaded: {e.Message}");
                    return recovered;
                }
                catch (Exception backup) when (backup is IOException or UnauthorizedAccessException or JsonException)
                {
                    throw new InvalidDataException($"Both {Path.GetFileName(path)} and its backup could not be loaded.", backup);
                }
            }
            throw;
        }
    }

    private static T Read<T>(string path, JsonSerializerOptions options) =>
        JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), options) ?? throw new JsonException("Empty local data.");
}
