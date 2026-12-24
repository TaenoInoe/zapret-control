using System.Globalization;
using System.Text;
using System.Text.Json;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class QualitySample
{
    public DateTime TimestampUtc { get; set; }
    public bool BypassRunning { get; set; }
    public string EngineId { get; set; } = "";
    public string Strategy { get; set; } = "";
    public string NetworkLabel { get; set; } = "";
    public int Reachable { get; set; }
    public int Total { get; set; }
    public int Score { get; set; }
    public int MaxScore { get; set; }
    public double LatencyMs { get; set; }
    public double AvailabilityPercent => MaxScore > 0 ? Math.Clamp(Score * 100.0 / MaxScore, 0, 100) : 0;
    public string StrategyKey => string.IsNullOrWhiteSpace(Strategy) ? "неизвестная стратегия" : Strategy;
}

public sealed class QualityEvent
{
    public DateTime TimestampUtc { get; set; }
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class QualityHistorySummary
{
    public string Strategy { get; set; } = "";
    public int Samples { get; set; }
    public double AverageAvailabilityPercent { get; set; }
    public double AverageLatencyMs { get; set; }
    public DateTime? LastUtc { get; set; }
    public DateTime? FirstUtc { get; set; }
}

/// <summary>Local-only JSONL history. No network, analytics or identifiers; capped to 90 days and 5000 samples.
/// Regular connection samples and notable automation events are stored separately under %APPDATA%\Zapret\control\history.</summary>
public sealed class ConnectionHistoryService
{
    private readonly string _dir;
    private readonly LogService _log;
    private readonly object _sync = new();
    public string SamplesPath => Path.Combine(_dir, "quality.jsonl");
    public string EventsPath => Path.Combine(_dir, "events.jsonl");
    public ConnectionHistoryService(AppPaths paths, LogService log)
    {
        _dir = Path.Combine(paths.ControlDir, "history"); _log = log;
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public void AddSample(QualitySample sample)
    {
        try
        {
            lock (_sync)
            {
                Directory.CreateDirectory(_dir);
                var all = ReadQualityUnsafe();
                all.Add(sample);
                var cutoff = DateTime.UtcNow.AddDays(-90);
                all = all.Where(x => x.TimestampUtc >= cutoff).OrderBy(x => x.TimestampUtc).TakeLast(5000).ToList();
                WriteAtomic(SamplesPath, all.Select(x => JsonSerializer.Serialize(x, Json)));
            }
        }
        catch (Exception ex) { _log.Warn("ИСТОРИЯ", "Не удалось сохранить замер качества: " + ex.Message); }
    }

    public void AddEvent(string kind, string text)
    {
        try
        {
            lock (_sync)
            {
                Directory.CreateDirectory(_dir);
                var all = ReadEventsUnsafe();
                all.Add(new QualityEvent { TimestampUtc = DateTime.UtcNow, Kind = kind, Text = text });
                all = all.Where(x => x.TimestampUtc >= DateTime.UtcNow.AddDays(-90)).TakeLast(1000).ToList();
                WriteAtomic(EventsPath, all.Select(x => JsonSerializer.Serialize(x, Json)));
            }
        }
        catch (Exception ex) { _log.Warn("ИСТОРИЯ", "Не удалось сохранить событие истории: " + ex.Message); }
    }

    public List<QualitySample> LoadSamples(DateTime? sinceUtc = null)
    {
        lock (_sync)
        {
            var all = ReadQualityUnsafe();
            if (sinceUtc is DateTime since) all = all.Where(x => x.TimestampUtc >= since).ToList();
            return all.OrderBy(x => x.TimestampUtc).ToList();
        }
    }

    public List<QualityEvent> LoadEvents(DateTime? sinceUtc = null)
    {
        lock (_sync)
        {
            var all = ReadEventsUnsafe();
            if (sinceUtc is DateTime since) all = all.Where(x => x.TimestampUtc >= since).ToList();
            return all.OrderBy(x => x.TimestampUtc).ToList();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            try { if (File.Exists(SamplesPath)) File.Delete(SamplesPath); if (File.Exists(EventsPath)) File.Delete(EventsPath); }
            catch (Exception ex) { _log.Warn("ИСТОРИЯ", "Не удалось очистить историю: " + ex.Message); throw; }
        }
    }

    private List<QualitySample> ReadQualityUnsafe()
    {
        var result = new List<QualitySample>();
        if (!File.Exists(SamplesPath)) return result;
        foreach (var line in File.ReadLines(SamplesPath, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try { if (JsonSerializer.Deserialize<QualitySample>(line, Json) is QualitySample s) result.Add(s); } catch { }
        }
        return result;
    }

    private List<QualityEvent> ReadEventsUnsafe()
    {
        var result = new List<QualityEvent>();
        if (!File.Exists(EventsPath)) return result;
        foreach (var line in File.ReadLines(EventsPath, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try { if (JsonSerializer.Deserialize<QualityEvent>(line, Json) is QualityEvent e) result.Add(e); } catch { }
        }
        return result;
    }

    private static void WriteAtomic(string path, IEnumerable<string> lines)
    {
        string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllLines(tmp, lines, new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    public static List<QualityHistorySummary> SummarizeByStrategy(IEnumerable<QualitySample> samples)
    {
        return samples.GroupBy(s => s.StrategyKey, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var list = g.ToList();
            var withLatency = list.Where(s => s.Reachable > 0 && s.LatencyMs > 0 && s.BypassRunning).ToList();
            return new QualityHistorySummary
            {
                Strategy = g.Key, Samples = list.Count,
                AverageAvailabilityPercent = list.Average(s => s.AvailabilityPercent),
                AverageLatencyMs = withLatency.Count > 0 ? withLatency.Average(s => s.LatencyMs) : 0,
                FirstUtc = list.Min(s => s.TimestampUtc), LastUtc = list.Max(s => s.TimestampUtc),
            };
        }).OrderByDescending(x => x.LastUtc).ThenBy(x => x.Strategy).ToList();
    }
}
