using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class EngineProvisioner
{
    // Revision suffix forces installed copies to pick up the official WinDivert DLL shipped by the public build.
    public const string ModernProvisionVersion = "2.0.0+windivert2.2.2";
    public const string OfficialWinDivertDllSha256 = "c1e060ee19444a259b2162f8af0f3fe8c4428a1c6f694dce20de194ac8d7d9a2";
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private readonly Assembly _assembly = typeof(EngineProvisioner).Assembly;

    public EngineProvisioner(AppPaths paths, LogService log)
    {
        _paths = paths;
        _log = log;
    }

    public void EnsureInstalled()
    {
        _paths.EnsureDirectories();
        bool freshClassic = EnsureEngine(
            _paths.ClassicDir, "classic-1.9.9d", "classic-1.9.9d.zip", "1.9.9d", "winws.exe");
        if (!TryRefreshModernWinDivert()) EnsureEngine(_paths.ModernDir, "modern-2.0.0", "modern-2.0.0.zip", ModernProvisionVersion, "winws2.exe");
        if (freshClassic) MigrateLegacyClassic();
        CleanupTuneFiles(_paths.ClassicDir);
        CleanupTuneFiles(_paths.ModernDir);
    }

    /// <summary>
    /// Upgrades an already extracted pre-3.10 modern engine in place. Only WinDivert.dll changed between the old
    /// bundled copy and the official v2.2.2 binary. A running winws2 may keep the old DLL loaded under a renamed
    /// backup; the replacement becomes active on its next start. If Windows denies the rename, the marker stays
    /// old so a later EnsureInstalled() after the service stops retries. Returns true when this method owns the
    /// modern provisioning decision, false when the normal full extraction path should run.
    /// </summary>
    private bool TryRefreshModernWinDivert()
    {
        string dir = _paths.ModernDir;
        string marker = Path.Combine(dir, ".zapret-control-version");
        string target = Path.Combine(dir, "bin", "WinDivert.dll");
        string expected = $"modern-2.0.0|{ModernProvisionVersion}|modern-2.0.0.zip";
        string legacy = "modern-2.0.0|2.0.0|modern-2.0.0.zip";
        if (!File.Exists(marker) || !File.Exists(target) || !File.Exists(Path.Combine(dir, "bin", "winws2.exe"))) return false;
        string current = File.ReadAllText(marker).Trim();
        if (string.Equals(current, expected, StringComparison.Ordinal))
        {
            try { if (File.Exists(target + ".pre-3.10-rollback")) File.Delete(target + ".pre-3.10-rollback"); } catch { }
            return true;
        }
        if (!string.Equals(current, legacy, StringComparison.Ordinal)) return false;
        string temp = Path.Combine(_paths.ControlDir, "temp", "windivert-refresh-" + Guid.NewGuid().ToString("N") + ".dll");
        string backup = target + ".pre-3.10-rollback";
        try
        {
            string existingHash = Convert.ToHexString(FileSHA256(target)).ToLowerInvariant();
            if (string.Equals(existingHash, OfficialWinDivertDllSha256, StringComparison.Ordinal))
            {
                File.WriteAllText(marker, expected);
                _log.Info("ЯДРО", "WinDivert modern уже совпадает с официальным v2.2.2; отметка ядра обновлена.");
                return true;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
            File.WriteAllBytes(temp, ReadModernWinDivert());
            try
            {
                if (File.Exists(backup)) File.Delete(backup);
                File.Move(target, backup);
                try { File.Move(temp, target); }
                catch
                {
                    try { if (!File.Exists(target) && File.Exists(backup)) File.Move(backup, target); } catch { }
                    throw;
                }
                try { File.Delete(backup); } catch { }
                File.WriteAllText(marker, expected);
                _log.Success("ЯДРО", "WinDivert modern обновлён до официального v2.2.2.");
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                _log.Warn("ЯДРО", $"WinDivert modern сейчас используется службой; обновление применится при следующем запуске обхода или приложении: {ex.Message}");
                return true;
            }
        }
        catch (Exception ex)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            _log.Warn("ЯДРО", "Не удалось подготовить обновление WinDivert modern: " + ex.Message);
            return true;
        }
    }

    private byte[] ReadModernWinDivert()
    {
        using var stream = _assembly.GetManifestResourceStream("ZapretControl.Core.Resources.modern-2.0.0.zip")
            ?? throw new InvalidOperationException("Встроенный ресурс modern-2.0.0.zip не найден.");
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = archive.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals("bin/WinDivert.dll", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("В modern-архиве нет bin/WinDivert.dll.");
        using var input = entry.Open();
        using var ms = new MemoryStream((int)entry.Length);
        input.CopyTo(ms);
        byte[] bytes = ms.ToArray();
        string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (!string.Equals(hash, OfficialWinDivertDllSha256, StringComparison.Ordinal))
            throw new InvalidDataException("Встроенный modern WinDivert.dll не совпадает с официальным v2.2.2.");
        return bytes;
    }

    private static byte[] FileSHA256(string path)
    {
        using var fs = File.OpenRead(path);
        return SHA256.HashData(fs);
    }

    private static void CleanupTuneFiles(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, "general (TUNE-*.bat")) File.Delete(f);
        }
        catch { }
    }

    private bool EnsureEngine(string dir, string id, string resourceName, string version, string exe)
    {
        var marker = Path.Combine(dir, ".zapret-control-version");
        var expected = $"{id}|{version}|{resourceName}";
        if (File.Exists(marker) && File.Exists(Path.Combine(dir, "bin", exe)) &&
            string.Equals(File.ReadAllText(marker).Trim(), expected, StringComparison.Ordinal))
            return false;

        _log.Info("ЯДРО", $"Распаковка встроенного ядра {id}…");
        var preserve = Path.Combine(_paths.ControlDir, "temp", "preserve-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.CreateDirectory(preserve);
                PreserveUserFiles(dir, preserve);
                Directory.Delete(dir, true);
            }
            Directory.CreateDirectory(dir);
            var fullResource = "ZapretControl.Core.Resources." + resourceName;
            using var stream = _assembly.GetManifestResourceStream(fullResource)
                ?? throw new InvalidOperationException("Встроенный ресурс ядра не найден: " + fullResource);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                var target = Path.GetFullPath(Path.Combine(dir, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Недопустимый путь в архиве ядра: " + entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, true);
            }
            if (Directory.Exists(preserve)) RestoreUserFiles(dir, preserve);
            File.WriteAllText(marker, expected);
            _log.Success("ЯДРО", $"{id} готово к работе.");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("ЯДРО", $"Не удалось установить {id}: {ex.Message}");
            throw;
        }
        finally
        {
            try { if (Directory.Exists(preserve)) Directory.Delete(preserve, true); } catch { }
        }
    }

    private static void PreserveUserFiles(string engineDir, string preserveDir)
    {
        // The lists directory is user-owned. On an engine update every existing file in it
        // wins over the archive copy, including built-in names such as list-general.txt.
        // This is intentionally stronger than "preserve *-user.txt": a customized
        // list-general.txt with 100k+ hosts must never be replaced by an upstream update.
        var lists = Path.Combine(engineDir, "lists");
        if (Directory.Exists(lists))
        {
            var keepLists = Path.Combine(preserveDir, "lists");
            Directory.CreateDirectory(keepLists);
            foreach (var f in Directory.EnumerateFiles(lists, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(lists, f);
                var dst = Path.Combine(keepLists, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(f, dst, true);
            }
        }
        var utils = Path.Combine(engineDir, "utils");
        if (Directory.Exists(utils))
        {
            var keepUtils = Path.Combine(preserveDir, "utils");
            Directory.CreateDirectory(keepUtils);
            foreach (var f in Directory.EnumerateFiles(utils, "*.enabled", SearchOption.TopDirectoryOnly))
                File.Copy(f, Path.Combine(keepUtils, Path.GetFileName(f)), true);
        }
        foreach (var f in Directory.EnumerateFiles(engineDir, "general (MY-*.bat").Concat(Directory.EnumerateFiles(engineDir, "general (AUTO-BEST*.bat")))
            File.Copy(f, Path.Combine(preserveDir, "bat-" + Path.GetFileName(f)), true);
    }

    private static void RestoreUserFiles(string engineDir, string preserveDir)
    {
        var lists = Path.Combine(engineDir, "lists");
        Directory.CreateDirectory(lists);
        var keepLists = Path.Combine(preserveDir, "lists");
        if (Directory.Exists(keepLists))
        {
            foreach (var f in Directory.EnumerateFiles(keepLists, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(keepLists, f);
                var dest = Path.Combine(lists, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(f, dest, true);
            }
        }
        var keepUtils = Path.Combine(preserveDir, "utils");
        if (Directory.Exists(keepUtils))
        {
            var utils = Path.Combine(engineDir, "utils");
            Directory.CreateDirectory(utils);
            foreach (var f in Directory.EnumerateFiles(keepUtils, "*.enabled", SearchOption.TopDirectoryOnly))
                File.Copy(f, Path.Combine(utils, Path.GetFileName(f)), true);
        }
        foreach (var f in Directory.EnumerateFiles(preserveDir, "bat-*", SearchOption.TopDirectoryOnly))
        {
            var dest = Path.Combine(engineDir, Path.GetFileName(f)["bat-".Length..]);
            File.Copy(f, dest, true);
        }
    }

    private void MigrateLegacyClassic()
    {
        try
        {
            var legacy = _paths.LegacyRoot;
            if (!Directory.Exists(legacy) || string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(_paths.ClassicDir), StringComparison.OrdinalIgnoreCase)) return;
            int copied = 0;
            var oldLists = Path.Combine(legacy, "lists");
            var newLists = Path.Combine(_paths.ClassicDir, "lists");
            if (Directory.Exists(oldLists))
            {
                foreach (var f in Directory.EnumerateFiles(oldLists, "*-user.txt").Concat(new[] { "ipset-all.txt", "ipset-all.txt.backup" }.Select(n => Path.Combine(oldLists, n)).Where(File.Exists)))
                {
                    var dest = Path.Combine(newLists, Path.GetFileName(f));
                    File.Copy(f, dest, true); copied++;
                }
            }
            foreach (var pat in new[] { "general (AUTO-BEST*.bat", "general (MY-*.bat)", "general (MY-*.bat" })
            {
                foreach (var f in Directory.EnumerateFiles(legacy, pat))
                {
                    var dest = Path.Combine(_paths.ClassicDir, Path.GetFileName(f));
                    if (!File.Exists(dest)) { File.Copy(f, dest); copied++; }
                }
            }
            if (copied > 0) _log.Info("МИГРАЦИЯ", $"Сохранены пользовательские данные прежнего GUI: файлов — {copied}.");
        }
        catch (Exception ex) { _log.Warn("МИГРАЦИЯ", "Не удалось перенести часть старых данных: " + ex.Message); }
    }

    public List<EngineInfo> GetEngines()
    {
        return new List<EngineInfo>
        {
            new()
            {
                Id = "modern-2.0.0", Name = "Zapret 2", Version = "2.0.0", Kind = EngineKind.Modern,
                Tagline = "Новое ядро · Lua-профили · winws2", RootPath = _paths.ModernDir, ExecutableName = "winws2.exe",
                IsAvailable = File.Exists(Path.Combine(_paths.ModernDir, "bin", "winws2.exe")),
                StrategyCount = SafeCountBats(_paths.ModernDir),
            },
            new()
            {
                Id = "classic-1.9.9d", Name = "Zapret Classic", Version = "1.9.9d", Kind = EngineKind.Classic,
                Tagline = "Проверенное ядро · winws", RootPath = _paths.ClassicDir, ExecutableName = "winws.exe",
                IsAvailable = File.Exists(Path.Combine(_paths.ClassicDir, "bin", "winws.exe")),
                StrategyCount = SafeCountBats(_paths.ClassicDir),
            }
        };
    }

    private static int SafeCountBats(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetFiles(dir, "general*.bat").Length : 0; } catch { return 0; }
    }
}
