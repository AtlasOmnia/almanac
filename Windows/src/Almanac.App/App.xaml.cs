using Microsoft.UI.Xaml;

namespace Almanac.App;

public partial class App : Application
{
    private Window? _window;

    /// <summary>%LOCALAPPDATA%\Almanac\crash.log: startup failures and unhandled exceptions, appended.</summary>
    internal static readonly string CrashLog = System.IO.Path.Combine(AppPaths.Root, "crash.log");
    private static System.Threading.Mutex? _instance;

    internal static void Log(string where, Exception? e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CrashLog)!);
            System.IO.File.AppendAllText(CrashLog, $"==== {DateTime.Now:O} {where}\n{e}\n");
        }
        catch { }
    }

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log("AppDomain.UnhandledException", a.ExceptionObject as Exception);
        UnhandledException += (_, a) => Log("XAML UnhandledException: " + a.Message, a.Exception);
        InitializeComponent();
    }

    /// <summary>Two copies would overwrite each other's calendar, so a second one shows the first instead.</summary>
    private static bool ClaimData()
    {
        _instance = new System.Threading.Mutex(true, @"Local\Almanac-" + AppPaths.DataId, out var first);
        if (first) return true;
        var window = FindWindow(null, "Almanac");
        if (window != 0) { if (IsIconic(window)) ShowWindow(window, 9); SetForegroundWindow(window); }
        return false;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern nint FindWindow(string? type, string title);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsIconic(nint window);

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            static bool Has(string option) => Environment.GetCommandLineArgs().Any(a => a.Equals(option, StringComparison.OrdinalIgnoreCase));
            if (Has("--clear-alerts")) { AlertScheduler.Clear(); Exit(); return; }
            var demo = Has("--demo");
            if (!demo && !ClaimData()) { Exit(); return; }
            _window = new MainWindow(demo);
            _window.Activate();
        }
        catch (Exception e)
        {
            Log("OnLaunched", e);
            throw;
        }
    }
}