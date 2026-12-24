using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Win32;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class SettingsStore
{
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private readonly object _sync = new();
    public string FilePath => _paths.SettingsFile;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public SettingsStore(AppPaths paths, LogService log)
    {
        _paths = paths;
        _log = log;
    }

    public AppSettings Load()
    {
        lock (_sync)
        {
            if (File.Exists(_paths.SettingsFile))
            {
                try
                {
                    var data = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_paths.SettingsFile), JsonOptions);
                    if (data is not null)
                    {
                        Normalize(data);
                        return data;
                    }
                }
                catch (Exception ex)
                {
                    try
                    {
                        var bad = _paths.SettingsFile + $".broken-{DateTime.Now:yyyyMMdd-HHmmss}";
                        File.Copy(_paths.SettingsFile, bad, true);
                        _log.Warn("НАСТРОЙКИ", $"Файл настроек повреждён, создан запасной вариант: {Path.GetFileName(bad)} ({ex.Message})");
                    }
                    catch { }
                }
            }

            var fresh = CreateMigratedDefaults();
            Normalize(fresh);
            SaveCore(fresh);
            _log.Info("НАСТРОЙКИ", $"Создана конфигурация: {_paths.SettingsFile}");
            return fresh;
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_sync)
        {
            Normalize(settings);
            SaveCore(settings);
        }
    }

    private void SaveCore(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.SettingsFile)!);
        var tmp = _paths.SettingsFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(tmp, _paths.SettingsFile, true);
    }

    public static void Normalize(AppSettings s)
    {
        s.SchemaVersion = 11;
        s.UiLanguage = string.Equals(s.UiLanguage, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
        s.QuickModes = (s.QuickModes ?? new()).Where(m => m is not null && QuickModePolicy.Slots.Contains(m.Slot) && !string.IsNullOrWhiteSpace(m.EngineId) && !string.IsNullOrWhiteSpace(m.StrategyFileName)).GroupBy(m => m.Slot).Select(g => g.Last()).ToList();
        if (s.Targets is null || s.Targets.Count == 0) s.Targets = DefaultTargets.Create();
        if (string.IsNullOrWhiteSpace(s.DnsPreset)) s.DnsPreset = "google-cloudflare";
        if (string.IsNullOrWhiteSpace(s.ActiveStrategy)) s.ActiveStrategy = "general (AUTO-BEST-2).bat";
        if (string.IsNullOrWhiteSpace(s.ActiveEngineId)) s.ActiveEngineId = "classic-1.9.9d";
        // Migrate installations that still point at the former private release channel.
        if (string.IsNullOrWhiteSpace(s.UpdateRepo) || string.Equals(s.UpdateRepo.Trim(), AppSettings.LegacyPrivateUpdateRepo, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.UpdateRepo.Trim(), AppSettings.FormerPublicUpdateRepo, StringComparison.OrdinalIgnoreCase))
            s.UpdateRepo = AppSettings.DefaultUpdateRepo;
        // Older settings could deserialize a null list for targets.
        foreach (var t in s.Targets)
        {
            if (t.Weight < 1) t.Weight = 1;
            if (string.IsNullOrWhiteSpace(t.Group)) t.Group = "Другое";
        }
        s.WatchdogIntervalMinutes = Math.Clamp(s.WatchdogIntervalMinutes, 1, 120);
        s.WatchdogFailureThreshold = Math.Clamp(s.WatchdogFailureThreshold, 2, 10);
        s.WatchdogMinScorePercent = Math.Clamp(s.WatchdogMinScorePercent, 40, 100);
        if (string.IsNullOrWhiteSpace(s.LastWatchdogResult)) s.LastWatchdogResult = s.WatchdogEnabled ? "Ожидание первой проверки" : "Выключен";
    }

    private AppSettings CreateMigratedDefaults()
    {
        var s = new AppSettings();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\zapret");
            var tag = key?.GetValue("zapret-discord-youtube") as string;
            var image = key?.GetValue("ImagePath") as string ?? "";
            if (!string.IsNullOrWhiteSpace(tag))
            {
                var classic = Path.Combine(_paths.ClassicDir, tag.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ? tag : tag + ".bat");
                var modern = Path.Combine(_paths.ModernDir, tag.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ? tag : tag + ".bat");
                if (image.Contains("winws2", StringComparison.OrdinalIgnoreCase) && File.Exists(modern))
                {
                    s.ActiveEngineId = "modern-2.0.0";
                    s.ActiveStrategy = Path.GetFileName(modern);
                }
                else if (File.Exists(classic))
                {
                    s.ActiveEngineId = "classic-1.9.9d";
                    s.ActiveStrategy = Path.GetFileName(classic);
                }
            }
            else
            {
                var best = Path.Combine(_paths.ClassicDir, "general (AUTO-BEST-2).bat");
                if (File.Exists(best)) s.ActiveStrategy = "general (AUTO-BEST-2).bat";
            }
        }
        catch { }
        return s;
    }
}
