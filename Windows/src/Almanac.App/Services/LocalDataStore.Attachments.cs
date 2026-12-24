using Almanac.Core;

namespace Almanac.App;

// Kept separate from LocalDataStore persistence: this index must never become a sync record.
internal sealed partial class LocalDataStore
{
    private AttachmentStore? _attachments;
    internal AttachmentStore Attachments => _attachments ??= new AttachmentStore(
        _demo ? DemoAttachmentStorage.CreateRoot() : Path.Combine(_root, "Attachments"));
}

internal static class DemoAttachmentStorage
{
    private static readonly List<string> Roots = [];

    static DemoAttachmentStorage()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Cleanup();
    }

    internal static string CreateRoot()
    {
        // Demo files are disposable and never touch real app data.
        // --demo-storage-root= allows packaged/test deployments to choose their own disposable parent.
        var temp = Path.Combine(Path.GetTempPath(), "Almanac");
        var option = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--demo-storage-root=", StringComparison.Ordinal));
        var parent = option is null ? Path.Combine(temp, "demo") : option["--demo-storage-root=".Length..];
        var root = Path.Combine(Path.GetFullPath(parent), "attachments-" + Guid.NewGuid().ToString("N"));
        lock (Roots) Roots.Add(root);
        return root;
    }

    internal static void Cleanup()
    {
        lock (Roots)
        {
            foreach (var root in Roots.ToArray())
            {
                try { if (Directory.Exists(root)) Directory.Delete(root, true); Roots.Remove(root); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { System.Diagnostics.Debug.WriteLine("Could not remove demo attachments: " + e.Message); }
            }
        }
    }
}
