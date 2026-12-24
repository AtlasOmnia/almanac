namespace Almanac.App;

internal static class AppPaths
{
    private const string RootOption = "--data-root=";
    private static readonly string? Custom = Environment.GetCommandLineArgs()
        .FirstOrDefault(a => a.StartsWith(RootOption, StringComparison.Ordinal))?[RootOption.Length..];

    /// <summary>User data folder. --data-root= keeps a test copy, and its alerts, apart from real data.</summary>
    internal static string Root { get; } = string.IsNullOrWhiteSpace(Custom)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Almanac")
        : Path.GetFullPath(Custom);
    internal static string NotificationId { get; } = string.IsNullOrWhiteSpace(Custom) ? "AtlasOmnia.Almanac" : "AtlasOmnia.Almanac." + DataId[..8];
    /// <summary>Identifies the data folder, so separate folders never share alerts or the single-copy lock.</summary>
    internal static string DataId => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(Root.ToUpperInvariant())))[..32];
}
