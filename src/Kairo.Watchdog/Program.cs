using System.Diagnostics;
using Kairo.Core;

namespace Kairo.Watchdog;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, KairoPaths.WatchdogMutexName, out bool isNew);
        if (!isNew)
            return;

        string baseDir = AppContext.BaseDirectory;
        string appExe = Path.Combine(baseDir, "Kairo.exe");
        if (!File.Exists(appExe))
        {
            KairoStore.AppendLog($"Watchdog could not find Kairo.exe at {appExe}");
            return;
        }

        KairoStore.AppendLog("Watchdog started.");

        while (true)
        {
            try
            {
                if (SecurityHelper.HasValidUnlockToken(KairoPaths.UnlockTokenFile, DateTimeOffset.UtcNow))
                {
                    KairoStore.AppendLog("Watchdog detected valid unlock token. Exiting.");
                    break;
                }

                bool isRunning = IsAppRunning();
                if (!isRunning)
                {
                    KairoStore.AppendLog("Kairo.exe not running — restarting in background mode.");
                    var psi = new ProcessStartInfo
                    {
                        FileName = appExe,
                        Arguments = "--background",
                        WorkingDirectory = baseDir,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    Process.Start(psi);
                }
            }
            catch (Exception ex)
            {
                KairoStore.AppendLog($"Watchdog error: {ex.Message}");
            }

            Thread.Sleep(2500);
        }
    }

    private static bool IsAppRunning()
    {
        var procs = Process.GetProcessesByName("Kairo");
        try
        {
            return procs.Length > 0;
        }
        finally
        {
            foreach (var p in procs)
                p.Dispose();
        }
    }
}
