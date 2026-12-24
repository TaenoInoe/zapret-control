using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class SharedStrategyDocument
{
    public string Format { get; set; } = StrategyShareService.FormatName;
    public int FormatVersion { get; set; } = 1;
    public string Title { get; set; } = "";
    public string EngineId { get; set; } = "";
    public string EngineVersion { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    public int Profiles { get; set; } = 1;
    public string CommandArgs { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Note { get; set; } = "Неподписанный пользовательский профиль. Содержит только аргументы winws; перед импортом проверьте команду.";
}

/// <summary>Portable single-strategy exchange. Export keeps only the extracted winws arguments and descriptive metadata:
/// no original batch text, paths, lists, settings, tokens or proxy secrets. Import builds a clean launcher and never executes cmd.exe.
/// Checksum detects accidental changes only; community files are not authenticated and require explicit confirmation.</summary>
public static class StrategyShareService
{
    public const string FormatName = "zapret-control-strategy";
    private static readonly Regex UnsafeArgs = new(@"[&|<>\r\n\0`]", RegexOptions.Compiled);
    private static readonly Regex SafeTitle = new(@"[^\p{L}\p{N} ._()\-]+", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static string Hash(string commandArgs) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(commandArgs))).ToLowerInvariant();

    public static OperationResult Export(StrategyDescriptor strategy, EngineInfo engine, out string json)
    {
        json = "";
        try
        {
            if (!File.Exists(strategy.FilePath)) return OperationResult.Fail("Файл стратегии не найден.");
            var raw = CommandBuilder.ExtractRawArguments(File.ReadAllText(strategy.FilePath, Encoding.UTF8), engine.ExecutableName);
            if (string.IsNullOrWhiteSpace(raw)) return OperationResult.Fail("В стратегии не найдена команда winws для экспорта.");
            var check = ValidateRaw(raw); if (!check.Ok) return check;
            var doc = new SharedStrategyDocument { Title = strategy.DisplayName, EngineId = engine.Id, EngineVersion = engine.Version, Description = strategy.Description, Tags = strategy.Tags.Take(8).ToList(), Profiles = strategy.ProfileCount, CommandArgs = raw, Sha256 = Hash(raw) };
            json = JsonSerializer.Serialize(doc, Json);
            return OperationResult.Good("Профиль подготовлен. В файл попали только название, описание, теги и аргументы winws — без исходного .bat и личных списков.");
        }
        catch (Exception ex) { return OperationResult.Fail("Не удалось экспортировать стратегию: " + ex.Message); }
    }

    public static OperationResult ValidateRaw(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return OperationResult.Fail("Пустая команда winws.");
        if (raw.Length > 24000) return OperationResult.Fail("Слишком длинная команда (лимит 24000 символов).");
        if (UnsafeArgs.IsMatch(raw)) return OperationResult.Fail("Команда содержит недопустимые для общего профиля символы перенаправления/оболочки (& | < > ` или перевод строки).");
        if (!raw.Contains("--wf-", StringComparison.OrdinalIgnoreCase) && !raw.Contains("--filter-", StringComparison.OrdinalIgnoreCase)) return OperationResult.Fail("В команде нет ожидаемых параметров --wf-/--filter-.");
        return OperationResult.Good();
    }

    public static OperationResult Validate(string? json, EngineInfo target, out SharedStrategyDocument? document)
    {
        document = null;
        if (string.IsNullOrWhiteSpace(json)) return OperationResult.Fail("Файл пуст.");
        if (Encoding.UTF8.GetByteCount(json) > 160000) return OperationResult.Fail("Файл слишком большой для одного профиля (лимит ~160 КБ).");
        try { document = JsonSerializer.Deserialize<SharedStrategyDocument>(json, Json); } catch (JsonException) { return OperationResult.Fail("Это не корректный JSON-файл профиля Zapret Control Panel."); }
        if (document is null) return OperationResult.Fail("Не удалось прочитать профиль.");
        if (document.Format != FormatName || document.FormatVersion != 1) return OperationResult.Fail("Неизвестный формат профиля. Нужен zapret-control-strategy версии 1.");
        if (!string.Equals(document.EngineId, target.Id, StringComparison.OrdinalIgnoreCase) || !string.Equals(document.EngineVersion, target.Version, StringComparison.OrdinalIgnoreCase)) return OperationResult.Fail($"Профиль предназначен для {document.EngineId} {document.EngineVersion}, а установлено ядро {target.Id} {target.Version}. Автоматически переносить параметры между поколениями winws небезопасно.");
        if (string.IsNullOrWhiteSpace(document.Title) || document.Title.Length > 80 || document.Description is null || document.Description.Length > 500 || document.Tags is null || document.Tags.Count > 12 || document.Tags.Any(t => t is null || t.Length > 30) || document.Profiles is < 1 or > 64) return OperationResult.Fail("Некорректные или слишком длинные метаданные профиля.");
        var raw = ValidateRaw(document.CommandArgs); if (!raw.Ok) return raw;
        if (!string.Equals(Hash(document.CommandArgs), document.Sha256, StringComparison.OrdinalIgnoreCase)) return OperationResult.Fail("Контрольная сумма не совпадает: файл повреждён или изменён после экспорта.");
        return OperationResult.Good();
    }

    public static string ProposedFileName(SharedStrategyDocument doc)
    {
        string slug = SafeTitle.Replace(doc.Title, "").Trim(' ', '.', '_', '-'); if (slug.Length == 0) slug = "profile"; if (slug.Length > 32) slug = slug[..32].Trim();
        return $"general (SHARED - {slug} - {doc.Sha256[..8]}).bat";
    }

    public static string BuildLauncher(SharedStrategyDocument doc, EngineInfo engine)
    {
        return $"@echo off\r\nrem Community strategy for {engine.Name} {engine.Version}. Imported by Zapret Control Panel; this script is never executed by cmd.exe.\r\ncd /d \"%~dp0\"\r\n\"%BIN%{engine.ExecutableName}\" {doc.CommandArgs}\r\n";
    }

    public static OperationResult Import(string json, EngineInfo target, out string importedFile, out string importedName)
    {
        importedFile = ""; importedName = "";
        var valid = Validate(json, target, out var doc); if (!valid.Ok || doc is null) return valid;
        try
        {
            string name = ProposedFileName(doc); string path = Path.Combine(target.RootPath, name);
            if (!Path.GetFullPath(path).StartsWith(Path.GetFullPath(target.RootPath).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return OperationResult.Fail("Недопустимый путь импорта.");
            if (File.Exists(path)) return OperationResult.Fail("Профиль с таким именем уже установлен; существующий файл не перезаписывается.");
            File.WriteAllText(path, BuildLauncher(doc, target), new UTF8Encoding(false));
            importedFile = path; importedName = name;
            return OperationResult.Good($"Профиль «{doc.Title}» импортирован как {name}. Он появился в списке стратегий; сам по себе не активирован.");
        }
        catch (Exception ex) { return OperationResult.Fail("Не удалось сохранить импортированный профиль: " + ex.Message); }
    }
}
