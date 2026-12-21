using System.Text;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

/// <summary>User-editable upstream engine switches. Only the documented control files are written; engine binaries and .bat profiles stay untouched.</summary>
public sealed class EngineOptionsService
{
    public const string DefaultPortRange = "1024-65535";
    public const string IpSetPlaceholder = "203.0.113.113/32";
    public static readonly string[] GameModes = { "disabled", "all", "tcp", "udp" };
    public static readonly string[] YoutubeWsModes = { "disabled", "ws-disorder", "ws-disorder2", "ws-fake" };
    public static readonly string[] IpSetModes = { "loaded", "any", "none" };
    private readonly LogService _log;

    public EngineOptionsService(LogService log) => _log = log;

    public EngineOptionsState Read(EngineInfo engine)
    {
        var state = new EngineOptionsState { EngineId = engine.Id, SupportsYoutubeWs = engine.Kind == EngineKind.Modern };
        ReadGameFilter(engine.RootPath, state);
        state.YoutubeWsMode = state.SupportsYoutubeWs ? ReadYoutubeWs(engine.RootPath) : "disabled";
        state.IpSetMode = ReadIpSetMode(Path.Combine(engine.RootPath, "lists", "ipset-all.txt"));
        return state;
    }

    public OperationResult Save(EngineInfo engine, string gameMode, string tcpRange, string udpRange, string youtubeMode, string ipSetMode)
    {
        gameMode = (gameMode ?? "").Trim().ToLowerInvariant();
        youtubeMode = (youtubeMode ?? "").Trim().ToLowerInvariant();
        ipSetMode = (ipSetMode ?? "").Trim().ToLowerInvariant();
        if (!GameModes.Contains(gameMode)) return OperationResult.Fail("Неизвестный режим Game Filter.");
        string? tcp = NormalizePortRange(tcpRange);
        string? udp = NormalizePortRange(udpRange);
        if (tcp is null) return OperationResult.Fail("Неверный диапазон TCP. Пример: 1024-65535 или 1024-1934,1936-65535.");
        if (udp is null) return OperationResult.Fail("Неверный диапазон UDP. Пример: 1024-65535 или 1024-1934,1936-65535.");
        bool supportsYoutube = engine.Kind == EngineKind.Modern;
        if (!supportsYoutube) youtubeMode = "disabled";
        if (!YoutubeWsModes.Contains(youtubeMode)) return OperationResult.Fail("Неизвестный режим YouTube WS.");
        if (!IpSetModes.Contains(ipSetMode)) return OperationResult.Fail("Неизвестный режим IPSet Filter.");

        string lists = Path.Combine(engine.RootPath, "lists");
        string ipFile = Path.Combine(lists, "ipset-all.txt");
        string ipBackup = ipFile + ".backup";
        string currentIp = ReadIpSetMode(ipFile);
        if (ipSetMode == "loaded" && currentIp != "loaded" && !IsLoadedBackup(ipBackup))
            return OperationResult.Fail("Нет сохранённого рабочего списка IPSet для режима «Загруженный». Сначала добавьте IP-адреса в список «IP-адреса для обхода».");

        try
        {
            Directory.CreateDirectory(Path.Combine(engine.RootPath, "utils"));
            var game = new StringBuilder();
            game.Append("mode=").Append(gameMode).Append("\r\n");
            game.Append("tcp=").Append(tcp).Append("\r\n");
            game.Append("udp=").Append(udp).Append("\r\n");
            WriteAtomic(Path.Combine(engine.RootPath, "utils", "game_filter.enabled"), game.ToString());
            if (supportsYoutube)
                WriteAtomic(Path.Combine(engine.RootPath, "utils", "youtube_ws.enabled"), "mode=" + youtubeMode + "\r\n");
            if (ipSetMode != currentIp) ApplyIpSetMode(ipFile, ipBackup, currentIp, ipSetMode);
            _log.Info("ЯДРО", $"Настройки {engine.Name} {engine.Version}: Game Filter={gameMode} [{tcp}; {udp}], YouTube WS={(supportsYoutube ? youtubeMode : "н/д")}, IPSet={ipSetMode}.");
            return OperationResult.Good("Настройки ядра сохранены.");
        }
        catch (Exception ex)
        {
            _log.Error("ЯДРО", "Не удалось сохранить переключатели: " + ex.Message);
            return OperationResult.Fail("Не удалось сохранить настройки ядра: " + ex.Message);
        }
    }

    private static void ReadGameFilter(string root, EngineOptionsState state)
    {
        string file = Path.Combine(root, "utils", "game_filter.enabled");
        state.GameFilterMode = "disabled";
        state.GameTcpRange = DefaultPortRange;
        state.GameUdpRange = DefaultPortRange;
        if (!File.Exists(file)) return;
        try
        {
            string mode = "disabled";
            foreach (var raw in File.ReadAllLines(file, Encoding.UTF8))
            {
                var kv = raw.Trim().Split('=', 2);
                if (kv.Length != 2) continue;
                string key = kv[0].Trim().ToLowerInvariant(), val = kv[1].Trim();
                if (key == "mode" && GameModes.Contains(val.ToLowerInvariant())) mode = val.ToLowerInvariant();
                else if (key == "all" && val.Length == 0) mode = "all";
                else if (key == "tcp")
                {
                    if (val.Length == 0) mode = "tcp";
                    else if (NormalizePortRange(val) is { } n) state.GameTcpRange = n;
                }
                else if (key == "udp")
                {
                    if (val.Length == 0) mode = "udp";
                    else if (NormalizePortRange(val) is { } n) state.GameUdpRange = n;
                }
            }
            state.GameFilterMode = mode;
        }
        catch { }
    }

    private static string ReadYoutubeWs(string root)
    {
        string file = Path.Combine(root, "utils", "youtube_ws.enabled");
        if (!File.Exists(file)) return "ws-disorder";
        try
        {
            foreach (var raw in File.ReadAllLines(file, Encoding.UTF8))
            {
                var m = System.Text.RegularExpressions.Regex.Match(raw, @"(?i)^\s*mode\s*=\s*([a-z][a-z0-9-]*)\s*$");
                if (m.Success)
                {
                    string val = m.Groups[1].Value.ToLowerInvariant();
                    return YoutubeWsModes.Contains(val) ? val : "ws-disorder";
                }
            }
        }
        catch { }
        return "ws-disorder";
    }

    public static string ReadIpSetMode(string file)
    {
        try
        {
            if (!File.Exists(file)) return "any";
            string text = File.ReadAllText(file);
            if (string.IsNullOrWhiteSpace(text)) return "any";
            return text.Contains(IpSetPlaceholder, StringComparison.Ordinal) ? "none" : "loaded";
        }
        catch { return "any"; }
    }

    private static bool IsLoadedBackup(string backup)
    {
        try { return File.Exists(backup) && ReadIpSetMode(backup) == "loaded"; }
        catch { return false; }
    }

    private static void ApplyIpSetMode(string file, string backup, string current, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (target == "loaded")
        {
            File.Copy(backup, file, true);
            return;
        }
        if (current == "loaded") File.Copy(file, backup, true);
        // "any" = empty file, rule applies to all addresses. "none" = sentinel that matches nothing.
        WriteAtomic(file, target == "any" ? "" : IpSetPlaceholder + "\r\n");
    }

    private static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    /// <summary>Validates comma-separated ports/ranges exactly like upstream service.bat, returning a normalized string or null.</summary>
    public static string? NormalizePortRange(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var output = new List<string>();
        foreach (var partRaw in raw.Split(',', StringSplitOptions.None))
        {
            string p = partRaw.Replace(" ", "").Replace("\t", "");
            if (p.Length == 0) return null;
            var bounds = p.Split('-');
            if (bounds.Length is < 1 or > 2) return null;
            if (!TryPort(bounds[0], out int start)) return null;
            int end = start;
            if (bounds.Length == 2 && !TryPort(bounds[1], out end)) return null;
            if (start > end) return null;
            output.Add(start == end ? start.ToString() : $"{start}-{end}");
        }
        return output.Count == 0 ? null : string.Join(",", output);
    }

    private static bool TryPort(string s, out int value)
    {
        value = 0;
        if (s.Length is < 1 or > 5 || s[0] == '0' || !s.All(char.IsAsciiDigit)) return false;
        return int.TryParse(s, out value) && value is >= 1 and <= 65535;
    }
}

public sealed class EngineOptionsState
{
    public string EngineId { get; set; } = "";
    public string GameFilterMode { get; set; } = "disabled";
    public string GameTcpRange { get; set; } = EngineOptionsService.DefaultPortRange;
    public string GameUdpRange { get; set; } = EngineOptionsService.DefaultPortRange;
    public bool SupportsYoutubeWs { get; set; }
    public string YoutubeWsMode { get; set; } = "disabled";
    public string IpSetMode { get; set; } = "any";
}
