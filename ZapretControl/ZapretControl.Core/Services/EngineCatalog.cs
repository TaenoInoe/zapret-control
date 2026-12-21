using System.Text.RegularExpressions;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class EngineCatalog
{
    private readonly EngineProvisioner _provisioner;

    public EngineCatalog(EngineProvisioner provisioner) => _provisioner = provisioner;

    public List<EngineInfo> Engines() => _provisioner.GetEngines();

    public List<StrategyDescriptor> Scan(string activeEngineId, string activeStrategy)
    {
        var result = new List<StrategyDescriptor>();
        foreach (var engine in Engines().Where(e => e.IsAvailable))
        {
            foreach (var file in Directory.EnumerateFiles(engine.RootPath, "general*.bat", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (name.Contains("(TUNE-", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var raw = File.ReadAllText(file);
                    var d = Describe(engine, file, name, raw);
                    d.IsActive = string.Equals(engine.Id, activeEngineId, StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(name, activeStrategy, StringComparison.OrdinalIgnoreCase);
                    result.Add(d);
                }
                catch { }
            }
        }
        return result
            .OrderByDescending(s => s.IsCustom)
            .ThenBy(s => s.Kind == EngineKind.Modern ? 0 : 1)
            .ThenBy(s => CategoryOrder(s.Category))
            .ThenBy(s => s.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public StrategyDescriptor? Find(List<StrategyDescriptor> all, string engineId, string file)
        => all.FirstOrDefault(s => s.EngineId.Equals(engineId, StringComparison.OrdinalIgnoreCase) && s.FileName.Equals(file, StringComparison.OrdinalIgnoreCase));

    private static int CategoryOrder(string c) => c switch
    {
        "Своя" => 0, "База" => 1, "ALT" => 2, "SIMPLE FAKE" => 3, "FAKE TLS AUTO" => 4, "Эксперимент" => 5, _ => 6,
    };

    private static StrategyDescriptor Describe(EngineInfo engine, string file, string name, string raw)
    {
        var friendly = name;
        if (friendly.StartsWith("general", StringComparison.OrdinalIgnoreCase)) friendly = friendly[7..];
        if (friendly.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)) friendly = friendly[..^4];
        friendly = friendly.Trim();
        if (friendly.StartsWith("(") && friendly.EndsWith(")")) friendly = friendly[1..^1].Trim();
        if (friendly.Length == 0) friendly = "Базовая";

        string category;
        if (name.Contains("AUTO-BEST", StringComparison.OrdinalIgnoreCase) || name.Contains("MY-BEST", StringComparison.OrdinalIgnoreCase)) category = "Своя";
        else if (friendly.StartsWith("ALT", StringComparison.OrdinalIgnoreCase)) category = "ALT";
        else if (friendly.StartsWith("SIMPLE FAKE", StringComparison.OrdinalIgnoreCase)) category = "SIMPLE FAKE";
        else if (friendly.StartsWith("FAKE TLS AUTO", StringComparison.OrdinalIgnoreCase)) category = "FAKE TLS AUTO";
        else if (friendly.Contains("EXP", StringComparison.OrdinalIgnoreCase)) category = "Эксперимент";
        else if (friendly.Equals("Базовая", StringComparison.OrdinalIgnoreCase)) category = "База";
        else category = "Другая";

        var tags = new List<string>();
        string lower = raw.ToLowerInvariant();
        if (engine.Kind == EngineKind.Modern) tags.Add("Lua");
        if (lower.Contains("--wf-tcp") || lower.Contains("--filter-tcp")) tags.Add("TCP");
        if (lower.Contains("--wf-udp") || lower.Contains("--filter-udp")) tags.Add("UDP");
        if (lower.Contains("quic")) tags.Add("QUIC");
        if (lower.Contains("youtube") || lower.Contains("googlevideo") || lower.Contains("list-google")) tags.Add("YouTube");
        if (lower.Contains("discord")) tags.Add("Discord");
        if (tags.Count == 0) tags.Add("DPI");
        int profiles = Math.Max(1, Regex.Matches(raw, @"(?i)(?:^|\s)--new(?=\s|$)").Count + 1);
        string description = category switch
        {
            "Своя" => "Личная стратегия, полученная автоматическим подбором. Можно запускать как обычную профильную стратегию.",
            "ALT" => "Альтернативная последовательность обработки пакетов. Хороший выбор, когда базовая стратегия перестала проходить.",
            "SIMPLE FAKE" => "Упрощённая FAKE-стратегия: минимум лишних воздействий на соединение.",
            "FAKE TLS AUTO" => "Усиленная FAKE-стратегия с подменой TLS/QUIC-пакетов — для более строгих провайдеров.",
            "Эксперимент" => "Экспериментальный набор методов для нестандартных случаев блокировки.",
            "База" => "Сбалансированный универсальный профиль для повседневного использования.",
            _ => "Профильная стратегия обхода DPI.",
        };
        bool custom = category == "Своя";
        return new StrategyDescriptor
        {
            EngineId = engine.Id, EngineName = engine.Name, EngineVersion = engine.Version, Kind = engine.Kind,
            FileName = name, FilePath = file, DisplayName = friendly, Category = category, Description = description,
            Tags = tags.Take(5).ToList(), ProfileCount = profiles, IsCustom = custom,
        };
    }
}
