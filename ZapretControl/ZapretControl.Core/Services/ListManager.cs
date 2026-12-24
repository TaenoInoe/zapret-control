using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class ListFileInfo
{
    public string EngineId { get; set; } = "";
    public string EngineName { get; set; } = "";
    public string EngineVersion { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FullPath { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Kind { get; set; } = "domain";
    public bool IsUserList { get; set; }
    public bool Recommended { get; set; }
    public int EntryCount { get; set; }
    public long SizeBytes { get; set; }
    public DateTime Modified { get; set; }
    public string Key => EngineId + "|" + FileName;
    public string CountText => Kind == "ip" ? $"{EntryCount} IP" : $"{EntryCount} {Plural(EntryCount, "домен", "домена", "доменов")}";
    public string KindLabel => Kind == "ip" ? "IP / CIDR" : "Домены";
    private static string Plural(int n, string one, string few, string many)
    {
        int m = n % 100;
        if (m is >= 11 and <= 14) return many;
        return (n % 10) switch { 1 => one, 2 or 3 or 4 => few, _ => many };
    }
}

public sealed class ListEditResult
{
    public bool Ok { get; set; }
    public int Added { get; set; }
    public int Removed { get; set; }
    public int Duplicates { get; set; }
    public List<string> Errors { get; set; } = new();
    public List<string> Values { get; set; } = new();
    public string Message { get; set; } = "";
}

/// <summary>
/// Safe editor for engine text lists. Additions append to the real list file; removals rewrite it.
/// Every mutation creates a timestamped backup under control\backups\lists. Built-in "example"
/// placeholders (needed by service.bat only to keep a user list non-empty) are hidden and are
/// restored when the last real user entry is removed.
/// </summary>
public sealed class ListManager
{
    private readonly AppPaths _paths;
    private readonly LogService? _log;
    private static readonly Regex InputSplit = new(@"[\s,;]+", RegexOptions.Compiled);
    private static readonly IdnMapping Idn = new();

    public ListManager(AppPaths paths, LogService? log = null)
    {
        _paths = paths;
        _log = log;
    }

    public string BackupsRoot => Path.Combine(_paths.ControlDir, "backups", "lists");

    public void EnsureUserFiles(IEnumerable<EngineInfo> engines)
    {
        foreach (var e in engines.Where(e => e.IsAvailable))
        {
            try
            {
                var dir = Path.Combine(e.RootPath, "lists");
                Directory.CreateDirectory(dir);
                EnsureFile(dir, "list-general-user.txt", "# Zapret Control Panel: личные домены для обхода\n");
                EnsureFile(dir, "list-exclude-user.txt", "# Zapret Control Panel: личные домены-исключения\n");
                EnsureFile(dir, "ipset-exclude-user.txt", "203.0.113.113/32\n");
            }
            catch (Exception ex) { _log?.Warn("СПИСКИ", $"Не удалось подготовить пользовательские списки {e.Name}: {ex.Message}"); }
        }
    }

    private static void EnsureFile(string dir, string name, string content)
    {
        var path = Path.Combine(dir, name);
        if (!File.Exists(path)) File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    public List<ListFileInfo> GetCatalog(IEnumerable<EngineInfo> engines)
    {
        var result = new List<ListFileInfo>();
        foreach (var e in engines.Where(e => e.IsAvailable))
        {
            var dir = Path.Combine(e.RootPath, "lists");
            if (!Directory.Exists(dir)) continue;
            var files = Directory.EnumerateFiles(dir, "*.txt", SearchOption.TopDirectoryOnly).ToList();
            foreach (var path in files)
            {
                var name = Path.GetFileName(path);
                var meta = Describe(name);
                var info = new ListFileInfo
                {
                    EngineId = e.Id, EngineName = e.Name, EngineVersion = e.Version, FileName = name, FullPath = path,
                    Title = meta.Title, Description = meta.Description, Kind = meta.Kind, IsUserList = meta.User, Recommended = meta.Recommended,
                    SizeBytes = new FileInfo(path).Length, Modified = File.GetLastWriteTime(path),
                };
                try { info.EntryCount = ReadEntries(info).Count; } catch { info.EntryCount = 0; }
                result.Add(info);
            }
        }
        return result
            .OrderByDescending(x => x.Recommended)
            .ThenBy(x => x.IsUserList ? 0 : 1)
            .ThenBy(x => x.Kind == "domain" ? 0 : 1)
            .ThenBy(x => x.FileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.EngineId)
            .ToList();
    }

    private static (string Title, string Description, string Kind, bool User, bool Recommended) Describe(string name)
    {
        var lower = name.ToLowerInvariant();
        bool ip = lower.StartsWith("ipset");
        return lower switch
        {
            "list-general-user.txt" => ("Личные домены", "Основной список для ваших сайтов. Рекомендуется: сохраняется при обновлениях ядра.", "domain", true, true),
            "list-exclude-user.txt" => ("Личные исключения", "Сайты, которые обход не должен затрагивать.", "domain", true, false),
            "list-general.txt" => ("Общий список доменов", "Большой встроенный список сайтов, для которых включается обход.", "domain", false, false),
            "list-google.txt" => ("Google и YouTube", "Домены YouTube, Google и связанных сервисов.", "domain", false, false),
            "list-exclude.txt" => ("Общие исключения", "Встроенные домены-исключения. Будьте аккуратны при удалении.", "domain", false, false),
            "ipset-all.txt" => ("IP-адреса для обхода", "Рабочий список IP/CIDR. Служебная строка 203.0.113.113/32 означает пустой режим.", "ip", false, false),
            "ipset-exclude-user.txt" => ("Личные исключения IP", "IP-адреса и подсети, исключённые из обработки обходом.", "ip", true, false),
            "ipset-exclude.txt" => ("Общие исключения IP", "Встроенные диапазоны: локальные сети, служебные адреса.", "ip", false, false),
            _ => (name, "Текстовый список доменов или IP-адресов.", ip || lower.Contains("ipset") ? "ip" : "domain", false, false),
        };
    }

    private static string? PlaceholderFor(ListFileInfo info)
    {
        if (!info.IsUserList && !info.FileName.Equals("ipset-all.txt", StringComparison.OrdinalIgnoreCase)) return null;
        return info.FileName.ToLowerInvariant() switch
        {
            "list-general-user.txt" or "list-exclude-user.txt" => "domain.example.abc",
            "ipset-exclude-user.txt" or "ipset-all.txt" => "203.0.113.113/32",
            _ => null,
        };
    }

    private static bool IsCommentOrEmpty(string raw)
    {
        var s = raw.Trim();
        return s.Length == 0 || s.StartsWith('#') || s.StartsWith("//");
    }

    public List<string> ReadEntries(ListFileInfo info)
    {
        var list = new List<string>();
        if (!File.Exists(info.FullPath)) return list;
        string? placeholder = PlaceholderFor(info);
        foreach (var line in File.ReadLines(info.FullPath, Encoding.UTF8))
        {
            if (IsCommentOrEmpty(line)) continue;
            var value = line.Trim();
            if (placeholder is not null && value.Equals(placeholder, StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(value);
        }
        return list;
    }

    public static List<string> SplitInput(string input)
        => InputSplit.Split(input ?? "").Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static bool TryNormalize(string kind, string raw, out string normalized, out string error)
    {
        normalized = ""; error = "";
        return kind == "ip" ? TryNormalizeIp(raw, out normalized, out error) : TryNormalizeDomain(raw, out normalized, out error);
    }

    private static bool TryNormalizeDomain(string raw, out string normalized, out string error)
    {
        normalized = ""; error = "";
        var s = (raw ?? "").Trim().Trim('\uFEFF');
        if (s.Length == 0) { error = "пустое значение"; return false; }
        try
        {
            if (s.Contains("://", StringComparison.Ordinal))
            {
                if (!Uri.TryCreate(s, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
                { error = "не удалось разобрать ссылку"; return false; }
                s = uri.IdnHost;
            }
            else
            {
                int slash = s.IndexOf('/'); if (slash > 0) s = s[..slash];
                int colon = s.IndexOf(':'); if (colon > 0 && s.IndexOf(':', colon + 1) < 0) s = s[..colon];
                s = s.Trim().TrimEnd('.');
                if (s.Length == 0) { error = "пустое значение"; return false; }
                if (s.StartsWith("*.", StringComparison.Ordinal)) { error = "указывайте домен без *., например example.com"; return false; }
                if (IPAddress.TryParse(s, out _)) { error = "это IP-адрес, а не домен — выберите IP-список"; return false; }
                s = Idn.GetAscii(s);
            }
        }
        catch (Exception) { error = "некорректное имя домена или IDN"; return false; }
        s = s.Trim().TrimEnd('.').ToLowerInvariant();
        if (s.Length == 0 || s.Length > 253) { error = "недопустимая длина домена"; return false; }
        if (!s.Contains('.')) { error = "нужен полный домен с зоной, например example.com"; return false; }
        var labels = s.Split('.');
        foreach (var label in labels)
        {
            if (label.Length is < 1 or > 63) { error = "недопустимая длина части домена"; return false; }
            if (label[0] == '-' || label[^1] == '-') { error = "часть домена не может начинаться или заканчиваться дефисом"; return false; }
            if (label.Any(c => !(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))) { error = "допустимы буквы, цифры и дефис"; return false; }
        }
        if (labels[^1].All(char.IsDigit)) { error = "IP-адрес не является доменом"; return false; }
        normalized = s;
        return true;
    }

    private static bool TryNormalizeIp(string raw, out string normalized, out string error)
    {
        normalized = ""; error = "";
        var s = (raw ?? "").Trim();
        if (s.Length == 0) { error = "пустое значение"; return false; }
        if (s.Contains("://", StringComparison.Ordinal) || (!s.Contains(':') && s.Contains('.') && char.IsLetter(s[0])))
        { error = "это домен, а не IP — выберите список доменов"; return false; }
        string addr = s; int? prefix = null;
        int slash = s.IndexOf('/');
        if (slash >= 0)
        {
            addr = s[..slash];
            var p = s[(slash + 1)..];
            if (!int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out int prefixValue))
            { error = "маска подсети должна быть числом"; return false; }
            prefix = prefixValue;
        }
        if (!IPAddress.TryParse(addr, out var ip)) { error = "некорректный IP-адрес"; return false; }
        int max = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (prefix is < 0 || prefix > max) { error = $"префикс должен быть от 0 до {max}"; return false; }
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        normalized = ip.ToString() + (prefix.HasValue ? "/" + prefix.Value : "");
        return true;
    }

    public Task<ListEditResult> AddEntriesAsync(ListFileInfo info, string rawInput)
        => Task.Run(() => AddEntries(info, rawInput));

    public ListEditResult AddEntries(ListFileInfo info, string rawInput)
    {
        var result = new ListEditResult();
        var tokens = SplitInput(rawInput);
        if (tokens.Count == 0) { result.Message = "Введите домен или IP-адрес."; return result; }
        var accepted = new List<string>();
        foreach (var token in tokens)
        {
            if (TryNormalize(info.Kind, token, out var normalized, out var error))
            {
                if (!accepted.Contains(normalized, StringComparer.OrdinalIgnoreCase)) accepted.Add(normalized);
            }
            else result.Errors.Add($"«{token}»: {error}");
        }
        if (accepted.Count == 0) { result.Message = "Ничего не добавлено: проверьте формат ввода."; return result; }
        var (lines, newline, hadBom) = LoadLines(info.FullPath);
        var placeholder = PlaceholderFor(info);
        if (info.IsUserList && placeholder is not null)
            lines.RemoveAll(l => l.Trim().Equals(placeholder, StringComparison.OrdinalIgnoreCase));
        var existing = new HashSet<string>(lines.Where(l => !IsCommentOrEmpty(l)).Select(l => l.Trim()), StringComparer.OrdinalIgnoreCase);
        foreach (var value in accepted)
        {
            if (!existing.Add(value)) { result.Duplicates++; continue; }
            lines.Add(value); result.Values.Add(value); result.Added++;
        }
        if (result.Added == 0)
        {
            // Keep the placeholder when nothing was actually added.
            result.Ok = result.Duplicates > 0;
            result.Message = result.Duplicates > 0 ? "Все значения уже есть в списке." : result.Message;
            return result;
        }
        Backup(info);
        WriteLines(info.FullPath, lines, newline, hadBom);
        result.Ok = true;
        result.Message = $"Добавлено: {result.Added}" + (result.Duplicates > 0 ? $" · уже было: {result.Duplicates}" : "");
        _log?.Success("СПИСКИ", $"{info.EngineName}: {info.FileName} — {result.Message} ({string.Join(", ", result.Values.Take(8))}).");
        return result;
    }

    public Task<ListEditResult> RemoveEntriesAsync(ListFileInfo info, IEnumerable<string> values)
        => Task.Run(() => RemoveEntries(info, values));

    public ListEditResult RemoveEntries(ListFileInfo info, IEnumerable<string> values)
    {
        var result = new ListEditResult();
        var targets = new HashSet<string>(values.Select(v => v.Trim()), StringComparer.OrdinalIgnoreCase);
        var (lines, newline, hadBom) = LoadLines(info.FullPath);
        int removed = lines.RemoveAll(l => !IsCommentOrEmpty(l) && targets.Contains(l.Trim()));
        if (removed == 0) { result.Message = "Значение не найдено в файле."; return result; }
        var placeholder = PlaceholderFor(info);
        if (info.IsUserList && placeholder is not null)
        {
            bool hasReal = lines.Any(l => !IsCommentOrEmpty(l) && !l.Trim().Equals(placeholder, StringComparison.OrdinalIgnoreCase));
            if (!hasReal) lines.Add(placeholder);
        }
        Backup(info);
        WriteLines(info.FullPath, lines, newline, hadBom);
        result.Ok = true; result.Removed = removed; result.Message = $"Удалено: {removed}";
        _log?.Info("СПИСКИ", $"{info.EngineName}: {info.FileName} — {result.Message} ({string.Join(", ", targets.Take(6))}).");
        return result;
    }

    private void Backup(ListFileInfo info)
    {
        if (!File.Exists(info.FullPath)) return;
        try
        {
            var dir = Path.Combine(BackupsRoot, info.EngineId);
            Directory.CreateDirectory(dir);
            var name = $"{info.FileName}.{DateTime.Now:yyyyMMdd-HHmmss-fff}.bak";
            File.Copy(info.FullPath, Path.Combine(dir, name), true);
            foreach (var old in Directory.EnumerateFiles(dir, info.FileName + ".*.bak").OrderByDescending(File.GetLastWriteTimeUtc).Skip(12).ToList())
            { try { File.Delete(old); } catch { } }
        }
        catch (Exception ex) { _log?.Warn("СПИСКИ", "Резервная копия списка не создана: " + ex.Message); }
    }

    private static (List<string> Lines, string Newline, bool HadBom) LoadLines(string path)
    {
        if (!File.Exists(path)) return (new List<string>(), "\n", false);
        byte[] bytes = File.ReadAllBytes(path);
        bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        string text = Encoding.UTF8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var parts = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        if (parts.Count > 0 && parts[^1].Length == 0) parts.RemoveAt(parts.Count - 1);
        return (parts, newline, bom);
    }

    private static void WriteLines(string path, List<string> lines, string newline, bool bom)
    {
        var text = string.Join(newline, lines) + newline;
        File.WriteAllText(path, text, new UTF8Encoding(bom));
    }
}
