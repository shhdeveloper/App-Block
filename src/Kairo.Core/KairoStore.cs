using System.Text.Json;

namespace Kairo.Core;

public sealed class KairoStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();

    public KairoStore()
    {
        KairoPaths.EnsureDirectories();
    }

    public AppSettings LoadSettings()
    {
        lock (_lock)
        {
            var settings = ReadJson<AppSettings>(KairoPaths.SettingsFile);
            if (settings is null)
            {
                settings = new AppSettings();
                SaveSettings(settings);
            }
            return settings;
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        lock (_lock)
        {
            WriteJsonAtomic(KairoPaths.SettingsFile, settings);
        }
    }

    public RuntimeState LoadState()
    {
        lock (_lock)
        {
            return ReadJson<RuntimeState>(KairoPaths.StateFile) ?? new RuntimeState();
        }
    }

    public void SaveState(RuntimeState state)
    {
        lock (_lock)
        {
            state.LastUpdatedUtc = DateTimeOffset.UtcNow;
            WriteJsonAtomic(KairoPaths.StateFile, state);
        }
    }

    public DailyUsageRecord LoadDailyUsage(string dayKey)
    {
        lock (_lock)
        {
            string path = KairoPaths.UsageFileForDay(dayKey);
            return ReadJson<DailyUsageRecord>(path) ?? new DailyUsageRecord { DayKey = dayKey };
        }
    }

    public void SaveDailyUsage(DailyUsageRecord record)
    {
        lock (_lock)
        {
            record.LastUpdatedUtc = DateTimeOffset.UtcNow;
            WriteJsonAtomic(KairoPaths.UsageFileForDay(record.DayKey), record);
        }
    }

    public List<DailyUsageRecord> LoadAllUsageRecords(int? maxDays = null)
    {
        lock (_lock)
        {
            KairoPaths.EnsureDirectories();
            var files = Directory.GetFiles(KairoPaths.UsageDirectory, "*.json")
                .OrderByDescending(Path.GetFileNameWithoutExtension, StringComparer.Ordinal)
                .ToList();

            if (maxDays.HasValue && maxDays.Value > 0)
                files = files.Take(maxDays.Value).ToList();

            var result = new List<DailyUsageRecord>(files.Count);
            foreach (var file in files)
            {
                var rec = ReadJson<DailyUsageRecord>(file);
                if (rec is not null)
                    result.Add(rec);
            }
            return result;
        }
    }

    public void WriteUnlockToken(TimeSpan validity, string reason = "uninstall")
    {
        lock (_lock)
        {
            var token = new UnlockToken
            {
                IssuedUtc = DateTimeOffset.UtcNow,
                ExpiresUtc = DateTimeOffset.UtcNow.Add(validity),
                Reason = reason
            };
            WriteJsonAtomic(KairoPaths.UnlockTokenFile, token);
        }
    }

    public void ClearUnlockToken()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(KairoPaths.UnlockTokenFile))
                    File.Delete(KairoPaths.UnlockTokenFile);
            }
            catch { }
        }
    }

    public static void AppendLog(string message)
    {
        try
        {
            KairoPaths.EnsureDirectories();
            string line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
            File.AppendAllText(KairoPaths.LogFile, line);
        }
        catch { }
    }

    private static T? ReadJson<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path))
                return null;
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static void WriteJsonAtomic<T>(string path, T value)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string temp = path + ".tmp";
        string json = JsonSerializer.Serialize(value, JsonOptions);
        File.WriteAllText(temp, json);
        File.Move(temp, path, overwrite: true);
    }
}
