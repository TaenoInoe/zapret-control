using System.Text;
using System.Text.RegularExpressions;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

/// <summary>
/// Reads the official Flowseal .bat launchers without executing cmd.exe and expands the same
/// variables that service.bat expands when it installs winws/winws2 as a Windows service.
/// </summary>
public static class CommandBuilder
{
    private static readonly Regex VarRx = new(@"%([A-Za-z_][A-Za-z0-9_]*)%", RegexOptions.Compiled);
    private static readonly Regex TokenRx = new("\"[^\"]*\"|\\S+", RegexOptions.Compiled);

    public static string? ExtractRawArguments(string batText, string exeName)
    {
        var lines = batText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("rem ", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("::") || trimmed.StartsWith("echo", StringComparison.OrdinalIgnoreCase)) continue;
            int idx = line.IndexOf(exeName, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            // Arguments to winws contain --wf-*/--filter-* switches; this also skips `echo` and comments.
            int wf = line.IndexOf("--wf-", idx, StringComparison.OrdinalIgnoreCase);
            int filt = line.IndexOf("--filter-", idx, StringComparison.OrdinalIgnoreCase);
            if (wf < 0 && filt < 0 && !line.TrimEnd().EndsWith('^')) continue;
            var tail = line[(idx + exeName.Length)..].TrimStart();
            // The executable is usually quoted ("%BIN%winws.exe"); skip its closing quote.
            if (tail.StartsWith('"')) tail = tail[1..].TrimStart();
            var sb = new StringBuilder(tail.Trim());
            while (i + 1 < lines.Length)
            {
                var current = sb.ToString().TrimEnd();
                if (!current.EndsWith('^')) break;
                sb.Clear().Append(current, 0, current.Length - 1);
                while (sb.Length > 0 && (sb[^1] == ' ' || sb[^1] == '\t')) sb.Length--;
                i++;
                // Flowseal's launchers visually group arguments: a caret line may be followed by blank lines.
                while (i < lines.Length && lines[i].Trim().Length == 0) i++;
                if (i >= lines.Length) break;
                sb.Append(' ').Append(lines[i].Trim());
            }
            var result = sb.ToString().Trim();
            // Strip any trailing caret and shell redirects that could follow the last argument.
            result = result.TrimEnd().TrimEnd('^').Trim();
            int redirect = result.IndexOf(" >", StringComparison.Ordinal);
            if (redirect >= 0) result = result[..redirect].Trim();
            // cmd.exe uses ^ to escape the next character (e.g. --dpi-desync-fake-tls=^! becomes "=!").
            // Continuation carets were already consumed above; the remaining ones are literal escapes.
            if (result.Length > 0) return result.Replace("^", "");
        }
        return null;
    }

    public static (string Executable, string Arguments) Build(StrategyDescriptor strategy, EngineInfo engine)
    {
        if (!File.Exists(strategy.FilePath)) throw new FileNotFoundException("Файл стратегии не найден", strategy.FilePath);
        if (!File.Exists(engine.ExecutablePath)) throw new FileNotFoundException("Исполняемый файл ядра не найден", engine.ExecutablePath);
        var raw = ExtractRawArguments(File.ReadAllText(strategy.FilePath, Encoding.UTF8), engine.ExecutableName)
            ?? throw new InvalidOperationException($"В файле {strategy.FileName} не найдена команда запуска {engine.ExecutableName}.");
        var args = Expand(raw, engine);
        return (engine.ExecutablePath, args);
    }

    public static string Expand(string raw, EngineInfo engine)
    {
        var bin = engine.RootPath.TrimEnd('\\') + "\\bin\\";
        var lists = engine.RootPath.TrimEnd('\\') + "\\lists\\";
        var lua = engine.RootPath.TrimEnd('\\') + "\\lua\\";
        var (game, gameTcp, gameUdp) = ReadGameFilter(engine);
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["BIN"] = bin, ["LISTS"] = lists, ["LUA"] = lua,
            ["GameFilter"] = game, ["GameFilterTCP"] = gameTcp, ["GameFilterUDP"] = gameUdp,
        };
        if (engine.Kind == EngineKind.Modern)
        {
            var (wsOptions, wsProfile) = ReadYoutubeWs(engine, lua);
            vars["YoutubeWSOptions"] = wsOptions;
            vars["YoutubeWSProfile"] = wsProfile;
            vars["YoutubeWSExtra"] = "";
            vars["YoutubeWSActions"] = "";
        }
        string expanded = VarRx.Replace(raw, m =>
        {
            if (vars.TryGetValue(m.Groups[1].Value, out var val)) return val;
            return m.Value;
        });
        var left = VarRx.Match(expanded);
        if (left.Success) throw new InvalidOperationException("Неизвестная переменная в стратегии: " + left.Value);
        return expanded;
    }

    public static (string Game, string Tcp, string Udp) ReadGameFilter(EngineInfo engine)
    {
        const string full = "1024-65535";
        var file = Path.Combine(engine.RootPath, "utils", "game_filter.enabled");
        string mode = "disabled";
        string tcpRange = full, udpRange = full;
        if (File.Exists(file))
        {
            try
            {
                var text = File.ReadAllText(file).Trim();
                if (text.Equals("all", StringComparison.OrdinalIgnoreCase) || text.Equals("tcp", StringComparison.OrdinalIgnoreCase) || text.Equals("udp", StringComparison.OrdinalIgnoreCase))
                    mode = text.ToLowerInvariant();
                else
                {
                    foreach (var line in text.Split('\n'))
                    {
                        var kv = line.Trim().Split('=', 2);
                        if (kv.Length != 2) continue;
                        if (kv[0].Equals("all", StringComparison.OrdinalIgnoreCase)) mode = "all";
                        else if (kv[0].Equals("mode", StringComparison.OrdinalIgnoreCase)) mode = kv[1].Trim().ToLowerInvariant();
                        else if (kv[0].Equals("tcp", StringComparison.OrdinalIgnoreCase) && kv[1].Trim().Length > 0) tcpRange = kv[1].Trim();
                        else if (kv[0].Equals("udp", StringComparison.OrdinalIgnoreCase) && kv[1].Trim().Length > 0) udpRange = kv[1].Trim();
                    }
                }
            }
            catch { }
        }
        return mode switch
        {
            "all" => (tcpRange, tcpRange, udpRange),
            "tcp" => (tcpRange, tcpRange, "12"),
            "udp" => (udpRange, "12", udpRange),
            _ => ("12", "12", "12"),
        };
    }

    private static (string Options, string Profile) ReadYoutubeWs(EngineInfo engine, string lua)
    {
        // This mirrors :youtube_ws_status from upstream service.bat 2.0.0.
        string requested = "ws-disorder";
        var file = Path.Combine(engine.RootPath, "utils", "youtube_ws.enabled");
        if (File.Exists(file))
        {
            try
            {
                var m = Regex.Match(File.ReadAllText(file), @"(?im)^\s*mode\s*=\s*([a-z][a-z0-9-]*)\s*$");
                if (m.Success) requested = m.Groups[1].Value.ToLowerInvariant();
            }
            catch { }
        }
        string actions = requested switch
        {
            "ws-fake" => "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero",
            "ws-disorder2" => "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero",
            "ws-disorder" => "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero",
            _ => "",
        };
        if (actions.Length == 0) return ("", "");
        string extra = requested == "ws-fake" ? " --blob=gz:0x00000000" : "";
        string options = $"--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"{lua}wssize-compensate.lua\" --lua-init=@\"{lua}wssize-retry.lua\"{extra}";
        string profile = $"--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello {actions} --new";
        return (options, profile);
    }

    public static List<string> SplitCommandLine(string commandLine)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        foreach (char c in commandLine)
        {
            if (c == '"') { quoted = !quoted; sb.Append(c); }
            else if (char.IsWhiteSpace(c) && !quoted) { if (sb.Length > 0) { result.Add(sb.ToString().Trim('"')); sb.Clear(); } }
            else sb.Append(c);
        }
        if (sb.Length > 0) result.Add(sb.ToString().Trim('"'));
        return result;
    }

    public static List<string> TokenizeForBat(string raw)
    {
        return TokenRx.Matches(raw).Cast<Match>().Select(m => m.Value).ToList();
    }
}
