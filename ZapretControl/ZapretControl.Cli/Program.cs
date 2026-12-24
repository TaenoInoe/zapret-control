using System.Text;
using ZapretControl.Core.Models;
using ZapretControl.Core.Services;

Console.OutputEncoding = new UTF8Encoding(false);
string command = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "help";
if (command is "help" or "-h" or "--help" or "/?")
{
    Console.WriteLine("Zapret Control Panel CLI 3.24.2 — те же локальные настройки, служба и журнал, что у GUI.\n");
    Console.WriteLine("  ZapretControl.Cli.exe status                 состояние службы, стратегии, паузы и Telegram-прокси");
    Console.WriteLine("  ZapretControl.Cli.exe start                  запустить активную стратегию как службу Windows");
    Console.WriteLine("  ZapretControl.Cli.exe stop                   остановить обход (ручная остановка, без таймера)");
    Console.WriteLine("  ZapretControl.Cli.exe pause [минуты]          пауза на N минут (по умолчанию 15) с заданием Windows");
    Console.WriteLine("  ZapretControl.Cli.exe pause until-reboot     пауза до перезагрузки Windows");
    Console.WriteLine("  ZapretControl.Cli.exe resume                 снять паузу и запустить обход");
    Console.WriteLine("  ZapretControl.Cli.exe probe                  проверить включённые цели и показать задержку");
    Console.WriteLine("  ZapretControl.Cli.exe history [дней]          краткая сводка локальной истории (по умолчанию 7)\n");
    Console.WriteLine("Для start/stop/pause/resume нужны права администратора (запустите терминал от имени администратора). Статус и probe доступны без них.");
    return 0;
}

var paths = new AppPaths();
paths.EnsureDirectories();
var log = new LogService(paths.LogsDir);
var provisioner = new EngineProvisioner(paths, log);
var catalog = new EngineCatalog(provisioner);
var store = new SettingsStore(paths, log);
string guiExe = Path.Combine(paths.ExeDir, "ZapretControl.exe");
var bypass = new BypassController(paths, log, store, provisioner, catalog, File.Exists(guiExe) ? guiExe : null);
var settings = bypass.Settings;
try
{
    switch (command)
    {
        case "status":
        {
            var st = bypass.GetStatus(); var pause = bypass.GetPauseInfo(); var proxy = new TgWsProxyService(paths, log).GetState();
            Console.WriteLine($"Zapret Control Panel {AppSettings.DefaultUpdateRepo} · локальные данные: {paths.ControlDir}");
            Console.WriteLine($"Обход: {(st.Running ? "РАБОТАЕТ" : pause.IsActive ? "ПАУЗА" : "ОСТАНОВЛЕН")} · служба {st.ServiceState} · автозапуск {(st.ServiceAuto && settings.ServiceAutoStart ? "вкл" : "выкл")}");
            Console.WriteLine($"Стратегия: {settings.ActiveEngineId}/{settings.ActiveStrategy} · ядро {(st.Running ? st.StrategyTag : "не запущено")}");
            if (pause.IsActive) Console.WriteLine(pause.Mode == BypassPauseMode.UntilReboot ? "Пауза: до перезагрузки Windows" : $"Пауза: до {pause.ResumeAtLocalLabel} · задание Windows {(pause.WindowsTaskScheduled ? "зарегистрировано" : "не зарегистрировано")}");
            else if (pause.IsExpired) Console.WriteLine("Пауза: срок истёк, будет снята при следующем запуске GUI или resume");
            Console.WriteLine($"Telegram-прокси: {(proxy.Running ? (proxy.Listening ? "работает " + proxy.Endpoint : "запускается") : proxy.ExternalInstanceRunning ? "работает (внешний экземпляр или запустите CLI от администратора для точного определения)" : "остановлен")} · сторож {(settings.TgProxyWatchdogEnabled ? "вкл" : "выкл")}");
            Console.WriteLine($"DNS-профиль: {(string.IsNullOrWhiteSpace(settings.DnsPreset) ? "автоматически" : settings.DnsPreset)} · история качества {(settings.QualityHistoryEnabled ? $"вкл/{settings.QualityHistoryIntervalMinutes} мин" : "выкл")}");
            return 0;
        }
        case "start":
        {
            var (strategy, _) = bypass.ResolveActive();
            if (strategy is null) { Console.Error.WriteLine("Активная стратегия не найдена. Откройте GUI и выберите стратегию."); return 1; }
            var r = await bypass.StartAsync(strategy, persist: true, autoStart: settings.ServiceAutoStart);
            Console.WriteLine(r.Message); return r.Ok ? 0 : 1;
        }
        case "stop":
        {
            var r = await bypass.StopAsync(); Console.WriteLine(r.Ok ? "Обход остановлен вручную. Автозапуск службы сохранён." : r.Message); return r.Ok ? 0 : 1;
        }
        case "pause":
        {
            var mode = args.Length > 1 ? args[1].Trim().ToLowerInvariant() : "15";
            if (mode is "until-reboot" or "reboot" or "reboot-only") { var r = await bypass.PauseUntilRebootAsync(); Console.WriteLine(r.Message); return r.Ok ? 0 : 1; }
            if (!double.TryParse(mode.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double minutes) || minutes < 1 || minutes > 10080) { Console.Error.WriteLine("Укажите минуты от 1 до 10080 или until-reboot."); return 2; }
            var result = await bypass.PauseAsync(TimeSpan.FromMinutes(minutes)); Console.WriteLine(result.Message); return result.Ok ? 0 : 1;
        }
        case "resume":
        {
            var pause = bypass.GetPauseInfo();
            if (pause.IsExpired) { var r = await bypass.ResumeExpiredPauseAsync(); Console.WriteLine(r.Message); return r.Ok ? 0 : 1; }
            var (strategy, _) = bypass.ResolveActive(); if (strategy is null) { Console.Error.WriteLine("Активная стратегия не найдена."); return 1; }
            var res = await bypass.StartAsync(strategy, persist: true, autoStart: settings.ServiceAutoStart); Console.WriteLine(res.Ok ? "Пауза снята. Обход запущен." : res.Message); return res.Ok ? 0 : 1;
        }
        case "probe":
        {
            var targets = settings.Targets.Where(t => t.IsEnabled).ToList(); if (targets.Count == 0) { Console.Error.WriteLine("Нет включённых целей."); return 1; }
            var diagnostics = new DiagnosticsService(new TargetProbeService()); var report = await diagnostics.RunAsync(targets, 4000);
            foreach (var o in report.Outcomes) Console.WriteLine($"{(o.Ok ? "OK " : "FAIL")} {o.Title,-26} {(o.Ok ? o.LatencyMs + " мс" : o.ShortStatus)}");
            Console.WriteLine($"Итог: {report.Score}/{report.MaxScore} · средняя задержка {(report.LatencyMs > 0 ? report.LatencyMs.ToString("0") + " мс" : "—")} · {report.Verdict}"); return report.Outcomes.Any(o => o.Ok) ? 0 : 1;
        }
        case "history":
        {
            int days = 7; if (args.Length > 1 && (!int.TryParse(args[1], out days) || days < 1 || days > 90)) { Console.Error.WriteLine("Укажите дней от 1 до 90."); return 2; }
            var history = new ConnectionHistoryService(paths, log); var samples = history.LoadSamples(DateTime.UtcNow.AddDays(-days));
            Console.WriteLine($"Локальная история за {days} дн.: замеров {samples.Count}.");
            foreach (var row in ConnectionHistoryService.SummarizeByStrategy(samples))
                Console.WriteLine($"{row.Strategy,-36} {row.Samples,4} зам. · доступность {row.AverageAvailabilityPercent:0.#}% · задержка {(row.AverageLatencyMs > 0 ? row.AverageLatencyMs.ToString("0") + " мс" : "—")} · последний {row.LastUtc?.ToLocalTime():dd.MM HH:mm}");
            var events = history.LoadEvents(DateTime.UtcNow.AddDays(-days)); Console.WriteLine($"Событий автоматики: {events.Count}."); foreach (var e in events.TakeLast(5)) Console.WriteLine($"  {e.TimestampUtc.ToLocalTime():dd.MM HH:mm} [{e.Kind}] {e.Text}");
            return 0;
        }
        default: Console.Error.WriteLine($"Неизвестная команда «{command}». Запустите без аргументов для справки."); return 2;
    }
}
catch (Exception ex) { Console.Error.WriteLine("Ошибка: " + ex.Message); return 1; }
