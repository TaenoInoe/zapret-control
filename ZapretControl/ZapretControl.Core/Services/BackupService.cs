using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class BackupManifest
{
    public int Format { get; set; } = 1;
    public string AppVersion { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public string Note { get; set; } = "";
    public List<BackupFileEntry> Files { get; set; } = new();
}

public sealed class BackupFileEntry
{
    public string Path { get; set; } = "";
    public long Length { get; set; }
    public string Sha256 { get; set; } = "";
}

public sealed class RestoreResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public int AppliedFiles { get; set; }
    public string PreRestoreBackupPath { get; set; } = "";
    public AppSettings? RestoredSettings { get; set; }
    public static RestoreResult Fail(string message) => new() { Ok = false, Message = message };
}

/// <summary>
/// Export/import of user-editable data only: settings (without any tokens), engine txt lists,
/// .bat strategies and utility enable-markers. GitHub tokens, the Telegram proxy secret/config,
/// binaries, logs and diagnostics reports are never included. Restore validates every file
/// against the archive manifest before touching the profile and snapshots current data first.
/// </summary>
public sealed class BackupService
{
    public const string ManifestName = "zapret-control-backup.json";
    public const int CurrentFormat = 1;
    public const long MaxExpandedBytes = 512L * 1024 * 1024;
    private const int MaxFiles = 10000;
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };
    private static readonly Regex Allowed = new(
        @"^engines/([A-Za-z0-9._-]+)/(?:([A-Za-z0-9 ._()\-]+\.bat)|lists/([A-Za-z0-9 ._()\-]+)|utils/([A-Za-z0-9 ._()\-]+\.enabled))$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public BackupService(AppPaths paths, LogService log) { _paths = paths; _log = log; }
    public string BackupsDir => Path.Combine(_paths.ControlDir, "backups");

    public OperationResult Export(string destination)
    {
        string tmp = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            if (string.IsNullOrWhiteSpace(destination)) return OperationResult.Fail("Не указан путь для резервной копии.");
            destination = Path.GetFullPath(destination);
            string? dir = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var manifest = new BackupManifest
            {
                Format = CurrentFormat, AppVersion = typeof(BackupService).Assembly.GetName().Version?.ToString(3) ?? "",
                CreatedUtc = DateTime.UtcNow, Note = "Zapret Control Panel: настройки, списки, стратегии и переключатели. Без токенов и секретов.",
            };
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                foreach (var (name, path) in CollectFiles())
                {
                    var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                    using (var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var output = entry.Open()) input.CopyTo(output);
                    manifest.Files.Add(new BackupFileEntry { Path = name, Length = new FileInfo(path).Length, Sha256 = HashFile(path) });
                }
                var m = zip.CreateEntry(ManifestName, CompressionLevel.Optimal);
                using var writer = new StreamWriter(m.Open(), new UTF8Encoding(false));
                writer.Write(JsonSerializer.Serialize(manifest, Json));
            }
            File.Move(tmp, destination, true);
            long size = new FileInfo(destination).Length;
            _log.Success("РЕЗЕРВНОЕ КОПИРОВАНИЕ", $"Создана резервная копия: {manifest.Files.Count} файлов, {size / 1024.0:0.0} КБ. Токены и секреты не включались.");
            return OperationResult.Good($"Резервная копия создана: {manifest.Files.Count} файлов, {size / 1024.0:0.0} КБ.");
        }
        catch (Exception ex)
        {
            _log.Error("РЕЗЕРВНОЕ КОПИРОВАНИЕ", "Ошибка экспорта: " + ex.Message);
            return OperationResult.Fail("Не удалось создать резервную копию: " + ex.Message);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    private List<(string Name, string Path)> CollectFiles()
    {
        var list = new List<(string Name, string Path)>();
        void Add(string name, string path) { if (File.Exists(path)) list.Add((name, path)); }
        Add("settings.json", _paths.SettingsFile);
        if (Directory.Exists(_paths.EnginesDir))
        {
            foreach (string engineDir in Directory.EnumerateDirectories(_paths.EnginesDir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                string engine = Path.GetFileName(engineDir);
                if (!Allowed.IsMatch($"engines/{engine}/general.bat")) continue;
                foreach (string file in Directory.EnumerateFiles(engineDir, "*.bat", SearchOption.TopDirectoryOnly))
                    Add($"engines/{engine}/{Path.GetFileName(file)}", file);
                string lists = Path.Combine(engineDir, "lists");
                if (Directory.Exists(lists))
                    foreach (string file in Directory.EnumerateFiles(lists, "*", SearchOption.TopDirectoryOnly))
                    {
                        string rel = $"engines/{engine}/lists/{Path.GetFileName(file)}";
                        if (Allowed.IsMatch(rel)) Add(rel, file);
                    }
                string utils = Path.Combine(engineDir, "utils");
                if (Directory.Exists(utils))
                    foreach (string file in Directory.EnumerateFiles(utils, "*.enabled", SearchOption.TopDirectoryOnly))
                    {
                        string rel = $"engines/{engine}/utils/{Path.GetFileName(file)}";
                        if (Allowed.IsMatch(rel)) Add(rel, file);
                    }
            }
        }
        return list.OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
    }

    public RestoreResult Restore(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath)) return RestoreResult.Fail("Файл резервной копии не найден.");
        string staging = Path.Combine(Path.GetTempPath(), "ZapretControl-restore-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staging);
            BackupManifest manifest;
            var verified = new List<BackupFileEntry>();
            using (var zip = ZipFile.OpenRead(archivePath))
            {
                var entries = zip.Entries.ToDictionary(e => e.FullName.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);
                if (!entries.TryGetValue(ManifestName, out var manifestEntry)) return RestoreResult.Fail("Это не резервная копия Zapret Control Panel: отсутствует манифест.");
                if (manifestEntry.Length > 512 * 1024) return RestoreResult.Fail("Манифест резервной копии слишком большой.");
                using (var mr = manifestEntry.Open()) manifest = JsonSerializer.Deserialize<BackupManifest>(mr, Json) ?? throw new InvalidDataException("Пустой манифест.");
                if (manifest.Format != CurrentFormat) return RestoreResult.Fail($"Формат резервной копии {manifest.Format} не поддерживается этой версией.");
                if (manifest.Files is null || manifest.Files.Count == 0) return RestoreResult.Fail("В резервной копии нет файлов для восстановления.");
                if (manifest.Files.Count > MaxFiles) return RestoreResult.Fail("В резервной копии слишком много файлов.");
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long total = 0;
                foreach (var file in manifest.Files)
                {
                    if (!IsAllowedRelative(file.Path) || !seen.Add(file.Path)) return RestoreResult.Fail("Резервная копия содержит недопустимый путь: " + file.Path);
                    if (file.Length < 0 || file.Length > MaxExpandedBytes || (total += file.Length) > MaxExpandedBytes) return RestoreResult.Fail("Резервная копия превышает допустимый размер.");
                    if (!entries.TryGetValue(file.Path, out var entry) || entry.Length != file.Length) return RestoreResult.Fail("В архиве отсутствует или повреждён файл: " + file.Path);
                    string target = Path.Combine(staging, file.Path.Replace('/', Path.DirectorySeparatorChar));
                    if (!Path.GetFullPath(target).StartsWith(Path.GetFullPath(staging) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return RestoreResult.Fail("Недопустимый путь в архиве.");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using (var input = entry.Open())
                    using (var output = File.Create(target)) input.CopyTo(output);
                    if (!string.Equals(HashFile(target), file.Sha256, StringComparison.OrdinalIgnoreCase)) return RestoreResult.Fail("Не совпала контрольная сумма файла: " + file.Path);
                    verified.Add(file);
                }
            }
            string stagedSettings = Path.Combine(staging, "settings.json");
            AppSettings? restoredSettings = null;
            if (File.Exists(stagedSettings))
            {
                restoredSettings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(stagedSettings, Encoding.UTF8), Json);
                if (restoredSettings is null) return RestoreResult.Fail("Не удалось прочитать настройки из резервной копии.");
                SettingsStore.Normalize(restoredSettings);
            }

            Directory.CreateDirectory(BackupsDir);
            string pre = Path.Combine(BackupsDir, $"pre-restore-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            if (File.Exists(pre)) pre = Path.Combine(BackupsDir, $"pre-restore-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.zip");
            var snapshot = Export(pre);
            if (!snapshot.Ok) return RestoreResult.Fail("Не удалось сохранить текущее состояние перед восстановлением: " + snapshot.Message);

            int applied = 0;
            foreach (var file in verified)
            {
                if (file.Path == "settings.json") continue;
                string src = Path.Combine(staging, file.Path.Replace('/', Path.DirectorySeparatorChar));
                string dst = Path.Combine(_paths.RoamingRoot, file.Path.Replace('/', Path.DirectorySeparatorChar));
                if (!Path.GetFullPath(dst).StartsWith(Path.GetFullPath(_paths.EnginesDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Цель вне папки engines.");
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                if (File.Exists(dst)) File.SetAttributes(dst, FileAttributes.Normal);
                File.Copy(src, dst, true);
                applied++;
            }
            _log.Success("РЕЗЕРВНОЕ КОПИРОВАНИЕ", $"Восстановлено файлов профиля: {applied}. Предыдущее состояние сохранено: {Path.GetFileName(pre)}.");
            return new RestoreResult { Ok = true, AppliedFiles = applied, RestoredSettings = restoredSettings, PreRestoreBackupPath = pre,
                Message = $"Восстановлено файлов: {applied}. Предыдущее состояние сохранено в резервной копии {Path.GetFileName(pre)}." };
        }
        catch (Exception ex)
        {
            _log.Error("РЕЗЕРВНОЕ КОПИРОВАНИЕ", "Ошибка восстановления: " + ex.Message);
            return RestoreResult.Fail("Не удалось восстановить резервную копию: " + ex.Message);
        }
        finally { try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { } }
    }

    public static bool IsAllowedRelative(string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains('\\') || relative.StartsWith('/')) return false;
        if (relative == "settings.json") return true;
        var m = Allowed.Match(relative);
        if (!m.Success) return false;
        string engine = m.Groups[1].Value;
        return engine != "." && engine != ".." && relative.Split('/').All(s => s != "." && s != ".." && s.Length > 0);
    }

    /// <summary>Copies restored values into the live settings object shared by all views.</summary>
    public static void ApplySettings(AppSettings dst, AppSettings src)
    {
        dst.ActiveEngineId = src.ActiveEngineId; dst.ActiveStrategy = src.ActiveStrategy;
        dst.ServiceAutoStart = src.ServiceAutoStart; dst.StartWithWindows = src.StartWithWindows;
        dst.StartMinimized = src.StartMinimized; dst.CloseToTray = src.CloseToTray; dst.MinimizeToTray = src.MinimizeToTray;
        dst.CheckEngineUpdates = src.CheckEngineUpdates; dst.DnsPreset = src.DnsPreset; dst.AccentColor = src.AccentColor;
        dst.DnsBackup = src.DnsBackup; dst.Targets = src.Targets; dst.AutotuneGenerateVariants = src.AutotuneGenerateVariants;
        dst.AutotuneDepth = src.AutotuneDepth; dst.AutotuneBothEngines = src.AutotuneBothEngines;
        dst.UpdateRepo = src.UpdateRepo; dst.CheckAppUpdates = src.CheckAppUpdates; dst.IncludePrereleaseUpdates = src.IncludePrereleaseUpdates;
        dst.WatchdogEnabled = src.WatchdogEnabled; dst.WatchdogIntervalMinutes = src.WatchdogIntervalMinutes; dst.WatchdogFailureThreshold = src.WatchdogFailureThreshold;
        dst.WatchdogMinScorePercent = src.WatchdogMinScorePercent; dst.WatchdogGoodEngineId = src.WatchdogGoodEngineId;
        dst.WatchdogGoodStrategy = src.WatchdogGoodStrategy; dst.WatchdogGoodSinceUtc = src.WatchdogGoodSinceUtc;
        dst.LastWatchdogCheckUtc = src.LastWatchdogCheckUtc; dst.LastWatchdogResult = src.LastWatchdogResult;
        dst.TgProxyWatchdogEnabled = src.TgProxyWatchdogEnabled;
        dst.NetworkProfilesEnabled = src.NetworkProfilesEnabled;
        dst.QualityHistoryEnabled = src.QualityHistoryEnabled;
        dst.QualityHistoryIntervalMinutes = Math.Clamp(src.QualityHistoryIntervalMinutes, 1, 60);
        dst.UiLanguage = string.Equals(src.UiLanguage, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
        dst.QuickModes = (src.QuickModes ?? new()).Where(m => m is not null && QuickModePolicy.Slots.Contains(m.Slot)).Select(m => new QuickMode { Slot = m.Slot, EngineId = m.EngineId, StrategyFileName = m.StrategyFileName }).ToList();
        dst.NetworkProfiles = (src.NetworkProfiles ?? new()).Select(p => new NetworkProfile
        {
            Id = p.Id, Name = p.Name, NetworkKey = p.NetworkKey, NetworkLabel = p.NetworkLabel, AdapterLabel = p.AdapterLabel,
            EngineId = p.EngineId, StrategyFileName = p.StrategyFileName, DnsMode = p.DnsMode, DnsPresetId = p.DnsPresetId,
            TelegramMode = p.TelegramMode, Enabled = p.Enabled,
        }).ToList();
        // Do not restore timestamps of diagnostics/update checks or first-run state from another machine.
    }

    private static string HashFile(string path) { using var fs = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant(); }
}
