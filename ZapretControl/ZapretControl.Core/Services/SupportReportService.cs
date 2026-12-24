using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

/// <summary>Creates a one-click, privacy-conscious support bundle for troubleshooting. No tokens, settings.json, list contents or package URLs are included.</summary>
public sealed class SupportReportService
{
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private readonly BypassController _bypass;
    private readonly DnsService _dns;
    private readonly DiagnosticsService _diagnostics;
    private readonly EngineOptionsService _options;
    private readonly TgWsProxyService? _tgProxy;
    private readonly string _appVersion;

    public SupportReportService(AppPaths paths, LogService log, BypassController bypass, DnsService dns, DiagnosticsService diagnostics, EngineOptionsService options, string appVersion, TgWsProxyService? tgProxy = null)
    {
        _paths = paths; _log = log; _bypass = bypass; _dns = dns; _diagnostics = diagnostics; _options = options; _appVersion = appVersion; _tgProxy = tgProxy;
    }

    public string ReportsDir => Path.Combine(_paths.ControlDir, "reports");

    public async Task<string> CreateAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(ReportsDir);
        var stamp = DateTime.Now;
        string zipPath = Path.Combine(ReportsDir, $"ZapretControl-diagnostics-{stamp:yyyyMMdd-HHmmss}.zip");
        var sb = new StringBuilder();
        sb.AppendLine($"Zapret Control Panel — диагностический отчёт");
        sb.AppendLine($"Сформирован: {stamp:yyyy-MM-dd HH:mm:ss} (локальное время)");
        sb.AppendLine($"Версия приложения: {_appVersion}");
        sb.AppendLine($"ОС: {RuntimeInformation.OSDescription}");
        sb.AppendLine($"Платформа: {RuntimeInformation.FrameworkDescription} · {RuntimeInformation.ProcessArchitecture} · 64-bit process={Environment.Is64BitProcess}");
        sb.AppendLine("Отчёт не содержит токен GitHub, settings.json, содержимого списков и ключей подписи.");
        sb.AppendLine();
        var settings = _bypass.Settings;
        sb.AppendLine("=== ОБХОД И СЛУЖБА ===");
        sb.AppendLine($"Активное ядро: {settings.ActiveEngineId}");
        sb.AppendLine($"Активная стратегия: {settings.ActiveStrategy}");
        sb.AppendLine($"Автозапуск службы в настройках: {settings.ServiceAutoStart}");
        sb.AppendLine($"Автозапуск оболочки: {settings.StartWithWindows}");
        var st = _bypass.GetStatus();
        sb.AppendLine($"Running={st.Running} ServiceRunning={st.ServiceRunning} ServiceInstalled={st.ServiceInstalled} ServiceAuto={st.ServiceAuto} ManagedByUs={st.IsManagedByUs}");
        sb.AppendLine($"Состояние службы: {st.ServiceState}; Tag={st.StrategyTag}; процессы движка={string.Join(",", st.EngineProcesses)}");
        sb.AppendLine($"IsOurImage={st.IsManagedByUs}; путь службы содержит наши engines={st.IsManagedByUs}");
        sb.AppendLine();
        sb.AppendLine("=== ЯДРА ===");
        foreach (var e in _bypass.Engines)
        {
            sb.AppendLine($"{e.Id}: available={e.IsAvailable}, version={e.Version}, strategies={e.StrategyCount}, exe={e.ExecutableName}");
            if (!e.IsAvailable) continue;
            try
            {
                var o = _options.Read(e);
                sb.AppendLine($"  GameFilter={o.GameFilterMode}; TCP={o.GameTcpRange}; UDP={o.GameUdpRange}; YoutubeWS={(o.SupportsYoutubeWs ? o.YoutubeWsMode : "н/д")}; IPSet={o.IpSetMode}");
                foreach (var bin in new[] { e.ExecutablePath, Path.Combine(e.RootPath, "bin", "WinDivert64.sys"), Path.Combine(e.RootPath, "bin", "WinDivert.dll") })
                    sb.AppendLine($"  {Path.GetFileName(bin)}: {(File.Exists(bin) ? "есть" : "ОТСУТСТВУЕТ")}");
            }
            catch (Exception ex) { sb.AppendLine("  ошибка чтения переключателей: " + ex.Message); }
            string lists = Path.Combine(e.RootPath, "lists");
            if (!Directory.Exists(lists)) { sb.AppendLine("  lists/: каталог отсутствует"); continue; }
            sb.AppendLine("  Списки (содержимое не включено):");
            foreach (var file in Directory.EnumerateFiles(lists, "*.txt", SearchOption.TopDirectoryOnly).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var fi = new FileInfo(file);
                    long lines = 0;
                    using (var fs = File.OpenRead(file))
                    using (var sr = new StreamReader(fs, Encoding.UTF8, true))
                    {
                        string? line;
                        while ((line = sr.ReadLine()) is not null) if (!string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith('#')) lines++;
                    }
                    string sha = HashFile(file);
                    sb.AppendLine($"    {fi.Name}: {lines} строк, {fi.Length} байт, изменён {fi.LastWriteTime:yyyy-MM-dd HH:mm:ss}, sha256={sha[..16]}…");
                }
                catch (Exception ex) { sb.AppendLine($"    {Path.GetFileName(file)}: ошибка чтения — {ex.Message}"); }
            }
        }
        sb.AppendLine();
        sb.AppendLine("=== DNS НА ПК ===");
        try
        {
            var dns = await _dns.QueryStatusAsync(settings.DnsPreset, ct).ConfigureAwait(false);
            sb.AppendLine($"Профиль={settings.DnsPreset}; DohEnabled={dns.DohEnabled}; DohMode={dns.DohMode}; ManagedOnPc={dns.IsManagedOnPc}; MatchesPreset={dns.MatchesPreset}; резервная копия={(settings.DnsBackup is null ? "нет" : "сохранена")}");
            foreach (var a in dns.Adapters)
                sb.AppendLine($"  {a.Name}: static={a.IsStatic}, DNS={string.Join(",", a.Servers)}, адаптер={a.Description}");
            if (dns.Adapters.Count == 0) sb.AppendLine("  Активных физических адаптеров с IPv4-шлюзом не найдено.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { sb.AppendLine("  Не удалось получить состояние DNS: " + ex.Message); }
        sb.AppendLine();
        sb.AppendLine("=== ВСТРОЕННЫЙ TG-WS-PROXY (FLOWSEAL, MIT) ===");
        try
        {
            if (_tgProxy is null) sb.AppendLine("Модуль не подключён к диагностике.");
            else
            {
                var tg = _tgProxy.GetState();
                sb.AppendLine($"Версия модуля: {TgWsProxyService.ModuleVersion} (закреплённый SHA-256 {TgWsProxyService.ExpectedSha256[..16]}…); установлен={tg.Installed}; запущен={tg.Running}; слушает={tg.Listening}; порт={tg.Port}; внешний экземпляр={tg.ExternalInstanceRunning}; порт занят другим={tg.PortBusyByOther}; автозапуск={tg.AutostartRegistered}.");
                sb.AppendLine($"Доступ из Tailscale: включён={tg.TailscaleAccessEnabled}; Tailscale активен={tg.TailscaleRunning}; адрес ПК={(tg.TailscaleAccessEnabled && tg.TailscaleIp.Length > 0 ? tg.TailscaleIp : "—")}; режим привязки={(tg.TailscaleAccessEnabled ? "0.0.0.0 + правило брандмауэра только для Tailscale" : "только 127.0.0.1")}.");
                sb.AppendLine("Секрет прокси и tg:// ссылка в отчёт намеренно не включаются.");
            }
        }
        catch (Exception ex) { sb.AppendLine("Не удалось прочитать состояние модуля: " + ex.Message); }
        sb.AppendLine();
        sb.AppendLine("=== ПРОВЕРКА ДОСТУПНОСТИ ЦЕЛЕЙ ===");
        try
        {
            var targets = settings.Targets.Where(t => t.IsEnabled).ToList();
            var report = await _diagnostics.RunAsync(targets, 5000, ct).ConfigureAwait(false);
            sb.AppendLine($"Итог: {report.Verdict} · {report.Score}/{report.MaxScore} · средняя задержка {report.LatencyMs:0} мс");
            foreach (var o in report.Outcomes)
                sb.AppendLine($"  {(o.Ok ? "OK " : "FAIL")} {o.Title}: {(o.Ok ? $"HTTP {o.HttpStatus} · {o.LatencyMs} мс" : $"этап {o.Stage}: {o.Detail}")}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { sb.AppendLine("  Проверка не выполнена: " + ex.Message); }
        sb.AppendLine();
        sb.AppendLine("=== ВОЗМОЖНЫЕ КОНФЛИКТЫ ===");
        sb.Append(ScanConflicts());

        string serviceText = sb.ToString();
        string logText = Redact(_log.ReadTodayTail(3000) ?? "");
        string scText = "";
        try
        {
            var qc = await ProcessRunner.RunAsync("sc.exe", new[] { "qc", "zapret" }, 8000, null, ct).ConfigureAwait(false);
            var q = await ProcessRunner.RunAsync("sc.exe", new[] { "query", "zapret" }, 8000, null, ct).ConfigureAwait(false);
            scText = "sc qc zapret:\r\n" + qc.Stdout + qc.Stderr + "\r\nsc query zapret:\r\n" + q.Stdout + q.Stderr;
        }
        catch { }
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            AddText(archive, "report.txt", serviceText);
            AddText(archive, "latest-log.txt", logText);
            if (scText.Length > 0) AddText(archive, "service-state.txt", scText);
        }
        _log.Success("ДИАГНОСТИКА", $"Диагностический отчёт создан: {zipPath}");
        return zipPath;
    }

    private string ScanConflicts()
    {
        var sb = new StringBuilder();
        try
        {
            var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "winws", "winws2" };
            var dpiNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "goodbyedpi", "goodbyedpi-12", "ciadpi", "byedpi", "spidertun", "zapret", "zapretui", "tgwsproxy" };
            var networkNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "wireguard", "openvpn", "outline", "clash", "clash-verge", "v2ray", "xray", "sing-box", "warp-svc", "warp", "proxifier", "nekoray", "amneziawg", "adguard" };
            var procs = Process.GetProcesses();
            var dpi = new List<string>(); var net = new List<string>(); var ourCount = 0;
            foreach (var p in procs)
            {
                try
                {
                    string name = p.ProcessName;
                    if (own.Contains(name)) { ourCount++; continue; }
                    if (dpiNames.Contains(name)) dpi.Add($"{name} (PID {p.Id})");
                    else if (networkNames.Contains(name) || name.StartsWith("goodbyedpi", StringComparison.OrdinalIgnoreCase)) net.Add($"{name} (PID {p.Id})");
                }
                catch { }
                finally { p.Dispose(); }
            }
            sb.AppendLine("Процессы движка winws/winws2 (наши): " + ourCount);
            sb.AppendLine(dpi.Count == 0 ? "Другие DPI-обходчики среди процессов не обнаружены." : "Найдены другие DPI-обходчики: " + string.Join("; ", dpi) + ". Они могут конфликтовать с zapret.");
            sb.AppendLine(net.Count == 0 ? "VPN/прокси-клиенты среди известных процессов не обнаружены." : "Обнаружены VPN/прокси-процессы (не обязательно конфликт, но могут влиять на маршрут/DNS): " + string.Join("; ", net));
        }
        catch (Exception ex) { sb.AppendLine("Не удалось перечислить процессы: " + ex.Message); }
        try
        {
            string hosts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
            if (File.Exists(hosts))
            {
                int yt = File.ReadLines(hosts).Count(l => { var t = l.Trim(); return t.Length > 0 && !t.StartsWith('#') && (t.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) || t.Contains("youtu.be", StringComparison.OrdinalIgnoreCase)); });
                sb.AppendLine(yt > 0 ? $"В hosts найдено активных записей YouTube/youtu.be: {yt}. Upstream предупреждает, что они могут мешать доступу." : "Активных записей YouTube в hosts не найдено.");
            }
            else sb.AppendLine("Файл hosts не найден.");
        }
        catch (Exception ex) { sb.AppendLine("Не удалось проверить hosts: " + ex.Message); }
        try
        {
            var r = ProcessRunner.RunAsync("sc.exe", new[] { "query", "type=", "service", "state=", "all" }, 8000).GetAwaiter().GetResult();
            var suspicious = new List<string>();
            using var reader = new StringReader(r.Stdout ?? "");
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                var t = line.Trim();
                if (!t.StartsWith("SERVICE_NAME:", StringComparison.OrdinalIgnoreCase)) continue;
                string name = t["SERVICE_NAME:".Length..].Trim();
                if (name.Equals("zapret", StringComparison.OrdinalIgnoreCase)) { suspicious.Add(name + " (наш)"); continue; }
                if (name.Contains("goodbye", StringComparison.OrdinalIgnoreCase) || name.Contains("ciadpi", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("byedpi", StringComparison.OrdinalIgnoreCase) || name.Contains("tgws", StringComparison.OrdinalIgnoreCase)) suspicious.Add(name);
            }
            sb.AppendLine(suspicious.Count == 0 ? "Похожих сторонних служб обхода не найдено." : "Похожие службы: " + string.Join(", ", suspicious));
        }
        catch (Exception ex) { sb.AppendLine("Список служб недоступен: " + ex.Message); }
        return sb.ToString();
    }

    private static string Redact(string text)
    {
        try
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (profile.Length > 0) text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }
        catch { }
        return text;
    }

    private static void AddText(ZipArchive archive, string name, string text)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(text);
    }

    private static string HashFile(string file)
    {
        using var fs = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }
}
