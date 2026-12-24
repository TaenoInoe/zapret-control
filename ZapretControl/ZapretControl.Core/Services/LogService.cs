using System.Text;

namespace ZapretControl.Core.Services;

public sealed class LogEntry
{
    public DateTime Time { get; init; } = DateTime.Now;
    public string Level { get; init; } = "info";
    public string Source { get; init; } = "APP";
    public string Message { get; init; } = "";
    public string TimeText => Time.ToString("HH:mm:ss");
    public string FullText => $"[{Time:yyyy-MM-dd HH:mm:ss}] [{Level.ToUpperInvariant()}] [{Source}] {Message}";
}

public sealed class LogService
{
    private readonly string _dir;
    private readonly object _sync = new();
    private readonly List<LogEntry> _recent = new();
    public event Action<LogEntry>? EntryAdded;

    public LogService(string logsDir)
    {
        _dir = logsDir;
        Directory.CreateDirectory(_dir);
    }

    public LogEntry Info(string source, string message) => Write("info", source, message);
    public LogEntry Success(string source, string message) => Write("success", source, message);
    public LogEntry Warn(string source, string message) => Write("warn", source, message);
    public LogEntry Error(string source, string message) => Write("error", source, message);

    public LogEntry Write(string level, string source, string message)
    {
        var entry = new LogEntry { Level = level, Source = source, Message = message.Replace("\r", " ").Replace("\n", " ") };
        lock (_sync)
        {
            _recent.Add(entry);
            if (_recent.Count > 2500) _recent.RemoveRange(0, _recent.Count - 2500);
            try
            {
                var path = Path.Combine(_dir, $"control-{entry.Time:yyyyMMdd}.log");
                File.AppendAllText(path, entry.FullText + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { /* logging must never crash the application */ }
        }
        try { EntryAdded?.Invoke(entry); } catch { }
        return entry;
    }

    public List<LogEntry> Snapshot()
    {
        lock (_sync) return _recent.ToList();
    }

    public string? ReadTodayTail(int maxLines = 1500)
    {
        try
        {
            var path = Path.Combine(_dir, $"control-{DateTime.Now:yyyyMMdd}.log");
            return File.Exists(path) ? string.Join(Environment.NewLine, File.ReadLines(path).TakeLast(maxLines)) : "";
        }
        catch { return null; }
    }

    public string ReadAllForExport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Zapret Control Panel — журнал приложения");
        sb.AppendLine($"Экспорт: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine(new string('─', 64));
        try
        {
            foreach (var file in Directory.EnumerateFiles(_dir, "control-*.log").OrderBy(x => x).TakeLast(14))
            {
                sb.AppendLine();
                sb.AppendLine($"# {Path.GetFileName(file)}");
                sb.AppendLine(File.ReadAllText(file));
            }
        }
        catch (Exception ex) { sb.AppendLine($"Не удалось прочитать журналы: {ex.Message}"); }
        return sb.ToString();
    }
}
