using System.IO;
using System.Text.RegularExpressions;
using Kairo.Core;
using Microsoft.Win32;

namespace Kairo.App.Services;

public sealed class InstalledAppInfo
{
    public string DisplayName { get; init; } = string.Empty;
    public string Publisher { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string InstallLocation { get; init; } = string.Empty;
    public string InstallDateLabel { get; init; } = string.Empty;
    public string UninstallString { get; init; } = string.Empty;
    public long EstimatedSizeKb { get; init; }
    public bool IsUsed { get; init; }
    public long TotalUsedSeconds { get; init; }

    public string SizeLabel
    {
        get
        {
            if (EstimatedSizeKb <= 0) return "—";
            double mb = EstimatedSizeKb / 1024.0;
            if (mb >= 1024) return $"{mb / 1024.0:0.0} GB";
            return $"{Math.Max(1, Math.Round(mb)):0} MB";
        }
    }
}

public static partial class InstalledAppsScanner
{
    private static readonly (RegistryHive Hive, RegistryView View, string SubKey)[] UninstallSources =
    [
        (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegistryHive.CurrentUser, RegistryView.Default, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
    ];

    private static readonly string[] NoiseKeywords =
    [
        "redistributable", "visual c++", "windows sdk", ".net runtime", ".net sdk",
        "asp.net", "update for", "security update", "hotfix", "click-to-run",
        "webview2", "universal crt", "windows software development", "driver package",
        "msvc", "targeting pack", "workload"
    ];

    public static List<InstalledAppInfo> Scan(IReadOnlyList<DailyUsageRecord> usageRecords)
    {
        // Aggregate all-time usage by normalized process name AND normalized display name.
        var usedSecondsByProc = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var usedSecondsByName = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        foreach (var day in usageRecords)
        {
            foreach (var entry in day.Apps.Values)
            {
                if (entry.ActiveSeconds <= 0) continue;
                string procKey = NormalizeToken(entry.ProcessName);
                string nameKey = NormalizeToken(entry.DisplayName);

                if (!string.IsNullOrEmpty(procKey))
                    usedSecondsByProc[procKey] = usedSecondsByProc.GetValueOrDefault(procKey) + entry.ActiveSeconds;
                if (!string.IsNullOrEmpty(nameKey))
                    usedSecondsByName[nameKey] = usedSecondsByName.GetValueOrDefault(nameKey) + entry.ActiveSeconds;
            }
        }

        var found = new Dictionary<string, InstalledAppInfo>(StringComparer.OrdinalIgnoreCase);

        foreach (var (hive, view, subKey) in UninstallSources)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var uninstallKey = baseKey.OpenSubKey(subKey, false);
                if (uninstallKey is null) continue;

                foreach (string name in uninstallKey.GetSubKeyNames())
                {
                    using var appKey = uninstallKey.OpenSubKey(name, false);
                    if (appKey is null) continue;

                    if (appKey.GetValue("SystemComponent") is int sysComp && sysComp == 1)
                        continue;

                    string displayName = (appKey.GetValue("DisplayName") as string)?.Trim() ?? "";
                    if (string.IsNullOrWhiteSpace(displayName)) continue;
                    if (displayName.Equals("Kairo", StringComparison.OrdinalIgnoreCase) ||
                        displayName.StartsWith("Kairo ", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (IsNoiseApp(displayName)) continue;
                    if (appKey.GetValue("ReleaseType") is string rel && !string.IsNullOrWhiteSpace(rel))
                        continue;

                    string publisher = (appKey.GetValue("Publisher") as string)?.Trim() ?? "";
                    string version = (appKey.GetValue("DisplayVersion") as string)?.Trim() ?? "";
                    string installLoc = (appKey.GetValue("InstallLocation") as string)?.Trim() ?? "";
                    string displayIcon = (appKey.GetValue("DisplayIcon") as string)?.Trim() ?? "";
                    string uninstallStr = (appKey.GetValue("UninstallString") as string)?.Trim() ?? "";
                    string installDateRaw = (appKey.GetValue("InstallDate") as string)?.Trim() ?? "";
                    long sizeKb = ConvertToLong(appKey.GetValue("EstimatedSize"));

                    string resolvedLoc = ResolveSavedLocation(installLoc, displayIcon, uninstallStr);

                    string dedupeKey = NormalizeToken(displayName);
                    if (string.IsNullOrEmpty(dedupeKey) || found.ContainsKey(dedupeKey))
                        continue;

                    long matchedSeconds = MatchUsageSeconds(displayName, resolvedLoc, usedSecondsByProc, usedSecondsByName);

                    found[dedupeKey] = new InstalledAppInfo
                    {
                        DisplayName = displayName,
                        Publisher = publisher,
                        Version = version,
                        InstallLocation = resolvedLoc,
                        InstallDateLabel = FormatInstallDate(installDateRaw),
                        UninstallString = uninstallStr,
                        EstimatedSizeKb = sizeKb,
                        IsUsed = matchedSeconds > 0,
                        TotalUsedSeconds = matchedSeconds
                    };
                }
            }
            catch
            {
                // Skip unreadable hives gracefully.
            }
        }

        return found.Values
            .OrderByDescending(a => a.EstimatedSizeKb)
            .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static long MatchUsageSeconds(
        string displayName,
        string installLocation,
        Dictionary<string, long> usedByProc,
        Dictionary<string, long> usedByName)
    {
        string normDisplay = NormalizeToken(displayName);
        if (usedByName.TryGetValue(normDisplay, out long exactName))
            return exactName;
        if (usedByProc.TryGetValue(normDisplay, out long exactProc))
            return exactProc;

        // Check substring match for common patterns (e.g. "Telegram Desktop" vs "telegram").
        foreach (var (proc, secs) in usedByProc)
        {
            if (proc.Length >= 4 && normDisplay.Contains(proc, StringComparison.OrdinalIgnoreCase))
                return secs;
        }

        foreach (var (name, secs) in usedByName)
        {
            if (name.Length >= 4 && (name.Contains(normDisplay, StringComparison.OrdinalIgnoreCase) ||
                                     normDisplay.Contains(name, StringComparison.OrdinalIgnoreCase)))
                return secs;
        }

        // Check executable names inside InstallLocation (shallow top-level only for speed).
        if (!string.IsNullOrWhiteSpace(installLocation) && Directory.Exists(installLocation))
        {
            try
            {
                foreach (var exe in Directory.EnumerateFiles(installLocation, "*.exe", SearchOption.TopDirectoryOnly).Take(12))
                {
                    string exeNorm = NormalizeToken(Path.GetFileNameWithoutExtension(exe));
                    if (!string.IsNullOrEmpty(exeNorm) && usedByProc.TryGetValue(exeNorm, out long exeSecs))
                        return exeSecs;
                }
            }
            catch { }
        }

        return 0;
    }

    private static string ResolveSavedLocation(string installLoc, string displayIcon, string uninstallStr)
    {
        if (!string.IsNullOrWhiteSpace(installLoc))
        {
            string cleaned = installLoc.Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(cleaned))
                return cleaned;
        }

        foreach (string candidate in new[] { displayIcon, uninstallStr })
        {
            string? folder = TryExtractDirectory(candidate);
            if (!string.IsNullOrWhiteSpace(folder))
                return folder;
        }

        return string.Empty;
    }

    private static string? TryExtractDirectory(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string text = raw.Trim();

        // Ignore Windows Installer / generic system commands.
        if (text.Contains("msiexec", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("rundll32", StringComparison.OrdinalIgnoreCase))
            return null;

        string pathPart;
        if (text.StartsWith('"'))
        {
            int endQuote = text.IndexOf('"', 1);
            pathPart = endQuote > 1 ? text[1..endQuote] : text.Trim('"');
        }
        else
        {
            int exeIdx = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            pathPart = exeIdx > 0 ? text[..(exeIdx + 4)] : text.Split(',')[0].Trim();
        }

        int commaIdx = pathPart.IndexOf(',');
        if (commaIdx > 0)
            pathPart = pathPart[..commaIdx];

        try
        {
            if (pathPart.Length >= 3 && pathPart[1] == ':' && pathPart[2] == '\\')
            {
                string? dir = Path.GetDirectoryName(pathPart);
                if (!string.IsNullOrWhiteSpace(dir))
                    return dir;
            }
        }
        catch { }
        return null;
    }

    private static bool IsNoiseApp(string displayName)
    {
        string lower = displayName.ToLowerInvariant();
        if (KbUpdateRegex().IsMatch(displayName)) return true;
        return NoiseKeywords.Any(lower.Contains);
    }

    private static string NormalizeToken(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string cleaned = NonAlphaNumRegex().Replace(raw.ToLowerInvariant(), "");
        return cleaned;
    }

    private static long ConvertToLong(object? value) => value switch
    {
        int i => i,
        long l => l,
        string s when long.TryParse(s, out long parsed) => parsed,
        _ => 0
    };

    private static string FormatInstallDate(string raw)
    {
        if (raw.Length == 8 &&
            int.TryParse(raw[..4], out int y) &&
            int.TryParse(raw[4..6], out int m) &&
            int.TryParse(raw[6..8], out int d))
        {
            try { return new DateTime(y, m, d).ToString("yyyy-MM-dd"); }
            catch { }
        }
        return "—";
    }

    [GeneratedRegex(@"[^a-z0-9]")]
    private static partial Regex NonAlphaNumRegex();

    [GeneratedRegex(@"\bKB\d{6,}\b", RegexOptions.IgnoreCase)]
    private static partial Regex KbUpdateRegex();
}
