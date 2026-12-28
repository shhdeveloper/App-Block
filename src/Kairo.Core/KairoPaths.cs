namespace Kairo.Core;

public static class KairoPaths
{
    public const string AppName = "Kairo";
    public const string AppMutexName = @"Local\Kairo_SingleInstance_App";
    public const string WatchdogMutexName = @"Local\Kairo_SingleInstance_Watchdog";
    public const string ShowWindowEventName = @"Local\Kairo_ShowMainWindow_Event";
    public const string UninstallEventName = @"Local\Kairo_RequestUninstall_Event";

    public static string DataDirectory { get; } = ResolveDataDirectory();
    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");
    public static string StateFile => Path.Combine(DataDirectory, "state.json");
    public static string UsageDirectory => Path.Combine(DataDirectory, "usage");
    public static string UnlockTokenFile => Path.Combine(DataDirectory, "uninstall.token");
    public static string LogFile => Path.Combine(DataDirectory, "kairo.log");

    public static string UsageFileForDay(string dayKey) =>
        Path.Combine(UsageDirectory, $"{dayKey}.json");

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(UsageDirectory);
    }

    private static string ResolveDataDirectory()
    {
        // Prefer ProgramData when writable (installed mode with shared ACL),
        // otherwise fall back cleanly to LocalAppData.
        string programData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            AppName);
        if (Directory.Exists(programData) && CanWriteToDirectory(programData))
            return programData;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppName);
    }

    private static bool CanWriteToDirectory(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, $".probe_{Guid.NewGuid():N}");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
