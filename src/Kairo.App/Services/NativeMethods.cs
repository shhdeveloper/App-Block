using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Kairo.App.Services;

internal static class NativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern uint GetTickCount();

    public static TimeSpan GetIdleDuration()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info))
            return TimeSpan.Zero;

        uint tickCount = unchecked((uint)Environment.TickCount);
        uint idleMs = unchecked(tickCount - info.dwTime);
        return TimeSpan.FromMilliseconds(idleMs);
    }

    public static (string ProcessName, string DisplayName, int ProcessId)? GetForegroundProcessInfo()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return null;

        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
            return null;

        try
        {
            using var proc = Process.GetProcessById((int)pid);
            string name = proc.ProcessName;
            if (string.IsNullOrWhiteSpace(name))
                return null;

            string display = name;
            try
            {
                string? desc = proc.MainModule?.FileVersionInfo?.FileDescription;
                if (!string.IsNullOrWhiteSpace(desc))
                    display = desc.Trim();
            }
            catch
            {
                // Access denied on elevated/system processes — fallback to process name.
            }

            return (name, display, (int)pid);
        }
        catch
        {
            return null;
        }
    }

    public static bool IsIgnoredSystemProcess(string processName)
    {
        return processName.Equals("Idle", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("LockApp", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("ScreenClippingHost", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("SearchHost", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase);
    }

    public static List<(string ProcessName, string DisplayName)> GetRunningUserApps()
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.MainWindowHandle == IntPtr.Zero) continue;
                string name = proc.ProcessName;
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (name.Equals("Kairo", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Equals("KairoWatchdog", StringComparison.OrdinalIgnoreCase)) continue;
                if (IsIgnoredSystemProcess(name)) continue;

                if (!seen.ContainsKey(name))
                {
                    string display = name;
                    try
                    {
                        string? desc = proc.MainModule?.FileVersionInfo?.FileDescription;
                        if (!string.IsNullOrWhiteSpace(desc))
                            display = desc.Trim();
                    }
                    catch { }
                    seen[name] = display;
                }
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }

        return seen
            .OrderBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();
    }
}
