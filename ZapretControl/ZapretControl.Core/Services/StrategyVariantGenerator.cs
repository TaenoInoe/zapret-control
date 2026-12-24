using System.Text;
using System.Text.RegularExpressions;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class GeneratedVariant
{
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Label { get; set; } = "";
    public string RawArguments { get; set; } = "";
}

/// <summary>
/// Builds a small, explainable set of new strategies from the best measured strategy.
/// Classic: repeats, TCP desync scheme, split position and fooling. Modern: Lua repeats and
/// fake-payload blobs. Every produced .bat is a normal launcher that the same catalog can run.
/// </summary>
public sealed class StrategyVariantGenerator
{
    public List<GeneratedVariant> Generate(StrategyDescriptor baseStrategy, EngineInfo engine, int round, int max, ISet<string> seenRaw)
    {
        var raw = CommandBuilder.ExtractRawArguments(File.ReadAllText(baseStrategy.FilePath, Encoding.UTF8), engine.ExecutableName);
        if (string.IsNullOrWhiteSpace(raw)) return new();
        seenRaw.Add(Normalize(raw));
        var candidates = engine.Kind == EngineKind.Modern ? ModernCandidates(raw) : ClassicCandidates(raw);
        var result = new List<GeneratedVariant>();
        int number = 0;
        foreach (var (label, mutated) in candidates)
        {
            if (result.Count >= max) break;
            var key = Normalize(mutated);
            if (key.Length == 0 || Normalize(mutated) == Normalize(raw) || seenRaw.Contains(key)) continue;
            number++;
            var name = $"general (TUNE-r{round}-{number}).bat";
            var path = Path.Combine(engine.RootPath, name);
            File.WriteAllText(path, BuildBatText(engine, label, mutated), new UTF8Encoding(false));
            seenRaw.Add(key);
            result.Add(new GeneratedVariant { FilePath = path, FileName = name, Label = label, RawArguments = mutated });
        }
        return result;
    }

    public static string BuildSavedWinner(string engineDir, EngineInfo engine, string raw, string note)
    {
        var path = Path.Combine(engineDir, "general (MY-BEST).bat");
        File.WriteAllText(path, BuildBatText(engine, "личная стратегия · " + note, raw), new UTF8Encoding(false));
        return path;
    }

    private static string Normalize(string s) => Regex.Replace(s.Trim(), @"\s+", " ");

    private static string BuildBatText(EngineInfo engine, string label, string raw)
    {
        var sb = new StringBuilder();
        sb.Append("@echo off\r\nchcp 65001 > nul\r\n");
        sb.Append(":: Zapret Control Panel — автоматически собранный вариант (").Append(label.Replace("\r", " ").Replace("\n", " ")).Append(")\r\n");
        sb.Append("cd /d \"%~dp0\"\r\n");
        sb.Append("set \"BIN=%~dp0bin\\\"\r\nset \"LISTS=%~dp0lists\\\"\r\n");
        if (engine.Kind == EngineKind.Modern) sb.Append("set \"LUA=%~dp0lua\\\"\r\n");
        sb.Append("start \"zapret: %~n0\" /min \"%~dp0bin\\").Append(engine.ExecutableName).Append("\" ^\r\n");
        var tokens = CommandBuilder.TokenizeForBat(raw);
        var line = new StringBuilder();
        for (int i = 0; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            if (line.Length > 0 && line.Length + tok.Length + 1 > 190)
            {
                sb.Append(line).Append(" ^\r\n");
                line.Clear();
            }
            if (line.Length > 0) line.Append(' ');
            line.Append(tok);
        }
        if (line.Length > 0) sb.Append(line).Append("\r\n");
        return sb.ToString();
    }

    private static List<(string Label, string Raw)> ClassicCandidates(string raw)
    {
        var pools = new List<List<(string, string)>>();
        var repeats = Regex.Matches(raw, @"--dpi-desync-repeats=(\d+)").Select(m => int.Parse(m.Groups[1].Value)).ToList();
        if (repeats.Count > 0)
        {
            int cur = repeats.GroupBy(x => x).OrderByDescending(g => g.Count()).First().Key;
            var pool = new List<(string, string)>();
            foreach (int n in new[] { cur + 2, cur + 4, cur - 2, cur + 6, cur - 3, cur + 1, cur - 1 }.Where(n => n >= 2 && n <= 16 && n != cur).Distinct())
                pool.Add(($"repeats = {n}", Regex.Replace(raw, @"(--dpi-desync-repeats=)\d+", "${1}" + n)));
            pools.Add(pool);
        }

        var tcpValues = new List<string>();
        foreach (var seg in SplitProfiles(raw))
        {
            if (!seg.Contains("--filter-tcp", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (Match m in Regex.Matches(seg, @"--dpi-desync=([a-z,-]+)", RegexOptions.IgnoreCase)) tcpValues.Add(m.Groups[1].Value.ToLowerInvariant());
        }
        if (tcpValues.Count > 0)
        {
            var cur = tcpValues.GroupBy(x => x).OrderByDescending(g => g.Count()).First().Key;
            var alts = new List<string>();
            if (cur.Contains("fakedsplit")) alts.AddRange(new[] { "fake,split", "fake,disorder", "split,disorder", "disorder", "fake" });
            else if (cur.Contains("split")) alts.AddRange(new[] { "fake,fakedsplit", "fake,disorder", "split,disorder", "disorder", "fake,split" });
            else if (cur.Contains("disorder")) alts.AddRange(new[] { "fake,split", "fake,fakedsplit", "fake,disorder", "split,disorder", "disorder" });
            else alts.AddRange(new[] { "fake,fakedsplit", "fake,split", "fake,disorder", "fake" });
            var pool = new List<(string, string)>();
            foreach (var alt in alts.Where(a => !a.Equals(cur, StringComparison.OrdinalIgnoreCase)).Distinct())
            {
                var mutated = ReplaceInTcpProfiles(raw, cur, alt);
                if (mutated != raw) pool.Add(($"TCP desync = {alt}", mutated));
            }
            pools.Add(pool);

            if (cur.Contains("split") || cur.Contains("disorder"))
            {
                var posPool = new List<(string, string)>();
                foreach (var pos in new[] { "1", "2", "midsld" })
                {
                    var mutated = AddSplitPosition(raw, cur, pos);
                    if (mutated != raw) posPool.Add(($"split-pos = {pos}", mutated));
                }
                if (posPool.Count > 0) pools.Add(posPool);
            }
        }

        var foolingMatches = Regex.Matches(raw, @"--dpi-desync-fooling=([a-z,]+)", RegexOptions.IgnoreCase);
        if (foolingMatches.Count > 0)
        {
            var pool = new List<(string, string)>();
            foreach (var alt in new[] { "md5sig", "badseq", "datanoack", "hopbyhost", "ts" })
            {
                var mutated = Regex.Replace(raw, @"(--dpi-desync-fooling=)[a-z,]+", "${1}" + alt, RegexOptions.IgnoreCase);
                if (mutated != raw && !foolingMatches.All(m => m.Groups[1].Value.Equals(alt, StringComparison.OrdinalIgnoreCase))) pool.Add(($"fooling = {alt}", mutated));
            }
            pools.Add(pool);
        }

        if (raw.Contains("fakedsplit-pattern=", StringComparison.OrdinalIgnoreCase))
        {
            var pool = new List<(string, string)>();
            var altPattern = raw.Contains("0x00000000", StringComparison.OrdinalIgnoreCase) ? "0x00" : "0x00000000";
            var mutated = Regex.Replace(raw, @"(--dpi-desync-fakedsplit-pattern=)0x[0-9a-fA-F]+", "${1}" + altPattern, RegexOptions.IgnoreCase);
            if (mutated != raw) pool.Add(($"fakedsplit-pattern = {altPattern}", mutated));
            pools.Add(pool);
        }
        return RoundRobin(pools);
    }

    private static List<(string Label, string Raw)> ModernCandidates(string raw)
    {
        var pools = new List<List<(string, string)>>();
        var repeatRx = new Regex(@"(--lua-desync=\S*?:repeats=)(\d+)", RegexOptions.IgnoreCase);
        var repeats = repeatRx.Matches(raw).Select(m => int.Parse(m.Groups[2].Value)).ToList();
        if (repeats.Count > 0)
        {
            int cur = repeats.GroupBy(x => x).OrderByDescending(g => g.Count()).First().Key;
            var pool = new List<(string, string)>();
            foreach (int n in new[] { cur + 1, cur - 1, cur + 2, cur - 2, cur + 3, cur - 3, cur + 4 }.Where(n => n >= 2 && n <= 16 && n != cur).Distinct())
                pool.Add(($"Lua repeats = {n}", repeatRx.Replace(raw, m => m.Groups[1].Value + n)));
            pools.Add(pool);
        }

        var blobMap = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["quic_google"] = new[] { "quic_google2", "quic_google3" },
            ["quic_google2"] = new[] { "quic_google3", "quic_google" },
            ["quic_google3"] = new[] { "quic_google2", "quic_google" },
            ["tls_google"] = new[] { "tls_google2", "tls_google3", "tls_sochi_park" },
            ["tls_google2"] = new[] { "tls_google3", "tls_sochi_park", "tls_google" },
            ["tls_google3"] = new[] { "tls_sochi_park", "tls_google2", "tls_google" },
            ["tls_sochi_park"] = new[] { "tls_google2", "tls_google3", "tls_4pda", "tls_5ka" },
            ["tls_4pda"] = new[] { "tls_google2", "tls_sochi_park", "tls_5ka" },
            ["tls_5ka"] = new[] { "tls_google2", "tls_sochi_park", "tls_4pda" },
            ["tls_awswaf"] = new[] { "tls_google2", "tls_sochi_park" },
            ["stun2"] = new[] { "stun" },
            ["stun"] = new[] { "stun2" },
        };
        var blobCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(raw, @"(?:--lua-desync=fake:[^\s]*?blob=)([A-Za-z0-9_]+)", RegexOptions.IgnoreCase))
        {
            var name = m.Groups[1].Value;
            if (!blobMap.ContainsKey(name)) continue;
            blobCounts[name] = blobCounts.GetValueOrDefault(name) + 1;
        }
        var blobPool = new List<(string, string)>();
        foreach (var kv in blobCounts.OrderByDescending(k => k.Value).ThenBy(k => k.Key))
        {
            foreach (var alt in blobMap[kv.Key])
            {
                var mutated = Regex.Replace(raw, @"(\bblob=)" + Regex.Escape(kv.Key) + @"\b", "${1}" + alt, RegexOptions.IgnoreCase);
                if (mutated != raw) blobPool.Add(($"fake blob {kv.Key} → {alt}", mutated));
            }
        }
        if (blobPool.Count > 0) pools.Add(blobPool);

        var posRx = new Regex(@"(--lua-desync=multisplit:pos=)([^\s:]+)", RegexOptions.IgnoreCase);
        var positions = posRx.Matches(raw).Select(m => m.Groups[2].Value).Distinct().ToList();
        if (positions.Count > 0)
        {
            var pool = new List<(string, string)>();
            var cur = positions[0];
            foreach (var alt in new[] { "1,midsld-1", "1,midsld", "1,2,midsld", "midsld", "1,sld+2" })
            {
                if (alt.Equals(cur, StringComparison.OrdinalIgnoreCase)) continue;
                var mutated = posRx.Replace(raw, m => m.Groups[1].Value + alt);
                if (mutated != raw) pool.Add(($"multisplit pos = {alt}", mutated));
            }
            if (pool.Count > 0) pools.Add(pool);
        }
        return RoundRobin(pools);
    }

    private static List<(string Label, string Raw)> RoundRobin(List<List<(string Label, string Raw)>> pools)
    {
        var result = new List<(string, string)>();
        int round = 0;
        while (pools.Any(p => p.Count > round))
        {
            foreach (var p in pools)
                if (p.Count > round) result.Add(p[round]);
            round++;
        }
        return result;
    }

    private static List<string> SplitProfiles(string raw)
    {
        return Regex.Split(raw, @"\s--new(?=\s|$)").Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
    }

    private static string ReplaceInTcpProfiles(string raw, string currentValue, string newValue)
    {
        var parts = Regex.Split(raw, @"(\s--new(?=\s|$))");
        var sb = new StringBuilder();
        foreach (var part in parts)
        {
            if (Regex.IsMatch(part, @"^--new\b")) { sb.Append(part); continue; }
            if (!part.Contains("--filter-tcp", StringComparison.OrdinalIgnoreCase)) { sb.Append(part); continue; }
            sb.Append(Regex.Replace(part, @"(--dpi-desync=)[a-z,]+", m =>
            {
                var val = m.Groups[0].Value[(m.Groups[1].Value.Length)..];
                return val.Equals(currentValue, StringComparison.OrdinalIgnoreCase) ? m.Groups[1].Value + newValue : m.Value;
            }, RegexOptions.IgnoreCase));
        }
        return sb.ToString();
    }

    private static string AddSplitPosition(string raw, string currentValue, string pos)
    {
        var parts = Regex.Split(raw, @"(\s--new(?=\s|$))");
        var sb = new StringBuilder();
        foreach (var part in parts)
        {
            if (Regex.IsMatch(part, @"^--new\b") || !part.Contains("--filter-tcp", StringComparison.OrdinalIgnoreCase)) { sb.Append(part); continue; }
            var m = Regex.Match(part, @"--dpi-desync=([a-z,]+)", RegexOptions.IgnoreCase);
            if (!m.Success || !m.Groups[1].Value.Equals(currentValue, StringComparison.OrdinalIgnoreCase) || part.Contains("--dpi-desync-split-pos", StringComparison.OrdinalIgnoreCase))
            { sb.Append(part); continue; }
            sb.Append(part.TrimEnd()).Append(" --dpi-desync-split-pos=").Append(pos);
        }
        return sb.ToString();
    }
}
