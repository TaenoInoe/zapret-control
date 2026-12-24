using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class BypassStatus
{
    public bool Running { get; set; }
    public bool ServiceRunning { get; set; }
    public bool ServiceInstalled { get; set; }
    public bool ServiceAuto { get; set; }
    public string ServiceState { get; set; } = "Не установлена";
    public string ImagePath { get; set; } = "";
    public string StrategyTag { get; set; } = "";
    public List<string> EngineProcesses { get; set; } = new();
    public bool IsManagedByUs { get; set; }
    public BypassPauseInfo Pause { get; set; } = new();
    public string ModeLabel => Running ? (ServiceRunning ? "Служба Windows" : "Автономный процесс") : "Остановлен";
}

public sealed class BypassController
{
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private readonly SettingsStore _store;
    private readonly EngineProvisioner _provisioner;
    private readonly EngineCatalog _catalog;
    private readonly PauseResumeScheduler _pauseScheduler;

    public ServiceManager Service { get; } = new();
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public AppSettings Settings { get; }
    public event Action? StateChanged;

    public BypassController(AppPaths paths, LogService log, SettingsStore store, EngineProvisioner provisioner, EngineCatalog catalog, string? pauseSchedulerExePath = null)
    {
        _paths = paths;
        _log = log;
        _store = store;
        _provisioner = provisioner;
        _catalog = catalog;
        _pauseScheduler = new PauseResumeScheduler(paths, log, pauseSchedulerExePath);
        Settings = store.Load();
    }

    public void SaveSettings()
    {
        _store.Save(Settings);
        StateChanged?.Invoke();
    }

    public List<EngineInfo> Engines => _catalog.Engines();
    public List<StrategyDescriptor> ScanStrategies() => _catalog.Scan(Settings.ActiveEngineId, Settings.ActiveStrategy);
    public (StrategyDescriptor? Strategy, EngineInfo? Engine) ResolveActive()
    {
        var all = ScanStrategies();
        var desc = _catalog.Find(all, Settings.ActiveEngineId, Settings.ActiveStrategy);
        if (desc is null) return (null, null);
        var engine = Engines.FirstOrDefault(e => e.Id == desc.EngineId);
        return (desc, engine);
    }

    public BypassStatus GetStatus()
    {
        var st = Service.GetStatus();
        var procs = ServiceManager.RunningEngineNames();
        bool managed = st.Installed && IsOurImage(st.ImagePath);
        bool running = st.IsRunning || procs.Count > 0;
        var pause = GetPauseInfo();
        return new BypassStatus
        {
            Running = running,
            ServiceRunning = st.IsRunning,
            ServiceInstalled = st.Installed,
            ServiceAuto = st.IsAuto,
            ServiceState = st.State,
            ImagePath = st.ImagePath,
            StrategyTag = st.StrategyTag,
            EngineProcesses = procs,
            IsManagedByUs = managed,
            // A running bypass always wins over stale pause flags (for example a service started by Windows or by the user).
            Pause = running ? new BypassPauseInfo() : pause,
        };
    }

    public BypassPauseInfo GetPauseInfo() => BypassPausePolicy.Evaluate(Settings, DateTime.UtcNow, BypassPausePolicy.CurrentBootId());

    /// <summary>Stops the bypass and persists a timed or reboot-bound automatic resume.</summary>
    public async Task<OperationResult> PauseAsync(TimeSpan duration, CancellationToken ct = default)
    {
        if (duration < TimeSpan.FromMinutes(1) || duration > TimeSpan.FromDays(7)) return OperationResult.Fail("Длительность паузы должна быть от 1 минуты до 7 суток.");
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stop = await StopCoreAsync(ct).ConfigureAwait(false);
            if (!stop.Ok) return OperationResult.Fail("Не удалось поставить обход на паузу: " + stop.Message);
            var until = DateTime.UtcNow.Add(duration);
            _pauseScheduler.Cancel();
            BypassPausePolicy.Clear(Settings);
            Settings.BypassPauseUntilUtc = until;
            _store.Save(Settings);
            _log.Info("ПАУЗА", $"Обход приостановлен до {until.ToLocalTime():dd.MM.yyyy HH:mm:ss}.");
            var scheduled = _pauseScheduler.Schedule(until);
            Settings.BypassPauseWindowsTaskScheduled = scheduled.Ok;
            _store.Save(Settings);
            StateChanged?.Invoke();
            return scheduled.Ok
                ? OperationResult.Good($"Пауза до {until.ToLocalTime():HH:mm}. Автовозобновление запланировано в Windows — сработает, даже если полностью закрыть Zapret Control Panel.")
                : OperationResult.Good($"Пауза до {until.ToLocalTime():HH:mm}. Автовозобновление при закрытом приложении не зарегистрировано; пока приложение открыто или в трее, оно возобновит обход само.");
        }
        finally { Gate.Release(); }
    }

    /// <summary>Stops the bypass for the current Windows boot. Autostart of the service is intentionally kept.</summary>
    public async Task<OperationResult> PauseUntilRebootAsync(CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stop = await StopCoreAsync(ct).ConfigureAwait(false);
            if (!stop.Ok) return OperationResult.Fail("Не удалось поставить обход на паузу: " + stop.Message);
            _pauseScheduler.Cancel();
            BypassPausePolicy.Clear(Settings);
            Settings.BypassPausedUntilReboot = true;
            Settings.BypassPauseBootId = BypassPausePolicy.CurrentBootId();
            _store.Save(Settings);
            _log.Info("ПАУЗА", "Обход приостановлен до перезагрузки Windows. Автозапуск службы сохранён.");
            StateChanged?.Invoke();
            return OperationResult.Good("Пауза до перезагрузки Windows.");
        }
        finally { Gate.Release(); }
    }

    /// <summary>Called by the UI heartbeat after a pause expired. Clears the persisted pause and starts the active strategy once.</summary>
    public Task<OperationResult> ResumeExpiredPauseAsync(CancellationToken ct = default) => ResumeExpiredCoreAsync(null, ct);

    /// <summary>Entry point for the hidden --resume-pause process launched by Task Scheduler. The expected UTC ticks prevent a stale task
    /// from overriding a pause that was cancelled, changed or rescheduled after this task was registered.</summary>
    public async Task<OperationResult> ResumeScheduledPauseAsync(long expectedDeadlineUtcTicks, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var pause = GetPauseInfo();
            if (pause.Mode != BypassPauseMode.Timed || pause.ResumeAtUtc?.Ticks != expectedDeadlineUtcTicks || !pause.IsExpired)
            {
                _log.Info("ПАУЗА", "Плановое задание Windows пропущено: срок паузы уже снят, изменён или ещё не наступил.");
                return OperationResult.Good("Плановое возобновление не требуется.");
            }
            _log.Info("ПАУЗА", $"Сработало задание планировщика Windows для паузы до {pause.ResumeAtUtc.Value.ToLocalTime():dd.MM.yyyy HH:mm:ss}.");
            return await ResumeExpiredCoreAsync(expectedDeadlineUtcTicks, ct).ConfigureAwait(false);
        }
        finally { Gate.Release(); }
    }

    private async Task<OperationResult> ResumeExpiredCoreAsync(long? scheduledTicks, CancellationToken ct)
    {
        var pause = GetPauseInfo();
        if (!pause.IsExpired) return OperationResult.Fail("Пауза ещё не завершена.");
        if (scheduledTicks is long expected && (pause.Mode != BypassPauseMode.Timed || pause.ResumeAtUtc?.Ticks != expected)) return OperationResult.Good("Плановое возобновление не требуется.");
        BypassPausePolicy.Clear(Settings);
        _store.Save(Settings);
        _pauseScheduler.Cancel();
        string reason = pause.Mode == BypassPauseMode.UntilReboot ? "Windows перезагружена" : "Таймер паузы истёк";
        _log.Info("ПАУЗА", $"{reason} — возобновляю обход автоматически.");
        var (strategy, _) = ResolveActive();
        if (strategy is null) { _log.Warn("ПАУЗА", "Автовозобновление невозможно: активная стратегия не найдена."); return OperationResult.Fail("Активная стратегия не найдена."); }
        var res = await InstallCoreAsync(strategy, persist: true, autoStart: Settings.ServiceAutoStart, ct).ConfigureAwait(false);
        if (res.Ok) _log.Success("ПАУЗА", $"Обход автоматически возобновлён после паузы · {strategy.FileName}.");
        else _log.Warn("ПАУЗА", "Не удалось автоматически возобновить обход: " + res.Message);
        return res;
    }

    private bool IsOurImage(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return false;
        var normalized = imagePath.Trim().Trim('"');
        return normalized.StartsWith(_paths.EnginesDir, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<OperationResult> StartAsync(StrategyDescriptor strategy, bool persist = true, bool? autoStart = null, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await InstallCoreAsync(strategy, persist, autoStart, ct).ConfigureAwait(false); }
        finally { Gate.Release(); }
    }

    /// <summary>Installs and starts the auto-starting Windows service. Caller owns <see cref="Gate"/>.</summary>
    public async Task<OperationResult> InstallCoreAsync(StrategyDescriptor strategy, bool persist = true, bool? autoStart = null, CancellationToken ct = default)
    {
        var engine = Engines.FirstOrDefault(e => e.Id == strategy.EngineId);
        if (engine is null || !engine.IsAvailable) return OperationResult.Fail("Ядро выбранной стратегии недоступно.");
        bool auto = autoStart ?? Settings.ServiceAutoStart;
        _log.Info("ОБХОД", $"Запуск: {strategy.DisplayName} · {engine.Name} {engine.Version}");
        var stop = await StopCoreAsync(ct).ConfigureAwait(false);
        if (!stop.Ok) _log.Warn("ОБХОД", "Прежняя служба остановлена не полностью: " + stop.Message);
        try
        {
            var (exe, args) = CommandBuilder.Build(strategy, engine);
            var binPath = $"\"{exe}\" {args}";
            var tag = Path.GetFileNameWithoutExtension(strategy.FileName);
            var res = await Service.InstallAndStartAsync(binPath, tag, auto, ct).ConfigureAwait(false);
            if (!res.Ok)
            {
                _log.Error("ОБХОД", res.Message);
                return res;
            }
            await Task.Delay(750, ct).ConfigureAwait(false);
            var after = Service.GetStatus();
            if (!after.IsRunning || !ServiceManager.IsEngineProcessRunning())
            {
                var msg = $"Служба установлена, но {engine.ExecutableName} не удержался в памяти. Проверьте целостность файлов ядра и журнал.";
                _log.Error("ОБХОД", msg);
                return OperationResult.Fail(msg);
            }
            if (persist)
            {
                Settings.ActiveEngineId = engine.Id;
                Settings.ActiveStrategy = strategy.FileName;
                Settings.ServiceAutoStart = auto;
            }
            bool pauseCleared = Settings.BypassPauseUntilUtc.HasValue || Settings.BypassPausedUntilReboot || Settings.BypassPauseBootId.Length > 0;
            if (pauseCleared) _pauseScheduler.Cancel();
            BypassPausePolicy.Clear(Settings);
            if (persist || pauseCleared) _store.Save(Settings);
            _log.Success("ОБХОД", auto ? $"Служба запущена. Автозапуск Windows включён · {strategy.FileName}" : $"Служба запущена вручную · {strategy.FileName}");
            StateChanged?.Invoke();
            return OperationResult.Good("Обход запущен.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.Error("ОБХОД", "Ошибка запуска: " + ex.Message);
            return OperationResult.Fail(ex.Message);
        }
    }

    public async Task<OperationResult> StopAsync(CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var res = await StopCoreAsync(ct).ConfigureAwait(false);
            if (res.Ok)
            {
                bool pauseCleared = Settings.BypassPauseUntilUtc.HasValue || Settings.BypassPausedUntilReboot || Settings.BypassPauseBootId.Length > 0;
                if (pauseCleared) _pauseScheduler.Cancel();
                BypassPausePolicy.Clear(Settings);
                if (pauseCleared) _store.Save(Settings);
                _log.Info("ОБХОД", "Обход остановлен вручную.");
            }
            StateChanged?.Invoke();
            return res;
        }
        finally { Gate.Release(); }
    }

    public async Task<OperationResult> StopCoreAsync(CancellationToken ct = default)
    {
        var res = await Service.StopAsync(TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        if (!res.Ok)
        {
            _log.Warn("СЛУЖБА", "Штатная остановка не удалась: " + res.Message);
            // Never leave an orphan engine running and blocking the next launch.
            ServiceManager.KillAllEngines();
            await Task.Delay(350, ct).ConfigureAwait(false);
            var st = Service.GetStatus();
            if (st.IsRunning && st.ProcessId > 0)
            {
                try { System.Diagnostics.Process.GetProcessById(st.ProcessId).Kill(true); } catch { }
                await Task.Delay(350, ct).ConfigureAwait(false);
            }
            // Give SCM a moment to notice that the service process has gone.
            for (int i = 0; i < 12; i++)
            {
                if (!Service.GetStatus().IsRunning) { res = OperationResult.Good(); break; }
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
        ServiceManager.KillAllEngines();
        await Task.Delay(120, ct).ConfigureAwait(false);
        // The service is stopped now, so a deferred embedded-engine refresh (for example the official WinDivert DLL) can be applied safely before the next start.
        try { _provisioner.EnsureInstalled(); }
        catch (Exception ex) { _log.Warn("ЯДРО", "Не удалось применить отложенное обновление встроенного ядра: " + ex.Message); }
        return res;
    }

    public async Task<OperationResult> RestartAsync(CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (s, _) = ResolveActive();
            if (s is null) return OperationResult.Fail("Активная стратегия не найдена.");
            return await InstallCoreAsync(s, true, Settings.ServiceAutoStart, ct).ConfigureAwait(false);
        }
        finally { Gate.Release(); }
    }

    /// <summary>Called right after the window opens. Keeps the selected bypass alive even after a reboot or crash.</summary>
    public async Task EnsureRunningAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var pause = GetPauseInfo();
            if (pause.IsActive)
            {
                bool physicallyRunning = Service.GetStatus().IsRunning || ServiceManager.IsEngineProcessRunning();
                if (!physicallyRunning)
                {
                    string until = pause.Mode == BypassPauseMode.UntilReboot ? "до перезагрузки Windows" : $"до {pause.ResumeAtLocalLabel}";
                    _log.Info("ПАУЗА", $"Автозапуск пропущен: обход на паузе {until}.");
                    return;
                }
                // Something outside the app already started the engine (manual SCM start, boot override). Running state wins.
                _pauseScheduler.Cancel();
                BypassPausePolicy.Clear(Settings);
                _store.Save(Settings);
                _log.Info("ПАУЗА", "Обход уже запущен внешним действием — сохранённая пауза снята.");
            }
            else if (pause.IsExpired)
            {
                _pauseScheduler.Cancel();
                BypassPausePolicy.Clear(Settings);
                _store.Save(Settings);
                _log.Info("ПАУЗА", pause.Mode == BypassPauseMode.UntilReboot ? "Windows перезагружена — пауза завершена, проверяю автозапуск." : "Таймер паузы истёк — проверяю автозапуск.");
            }
            var (strategy, _) = ResolveActive();
            if (strategy is null)
            {
                var all = ScanStrategies();
                strategy = all.FirstOrDefault(s => s.IsCustom) ?? all.FirstOrDefault(s => s.FileName.Equals("general.bat", StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault();
                if (strategy is null) return;
                Settings.ActiveEngineId = strategy.EngineId;
                Settings.ActiveStrategy = strategy.FileName;
                _store.Save(Settings);
            }
            if (!Settings.ServiceAutoStart)
            {
                var st = Service.GetStatus();
                if (st.Installed && st.IsAuto) Service.SetStartType(false);
                return;
            }
            var status = Service.GetStatus();
            var engine = Engines.FirstOrDefault(e => e.Id == strategy.EngineId);
            bool imageMatches = IsOurImage(status.ImagePath)
                && !string.IsNullOrEmpty(engine?.ExecutableName)
                && status.ImagePath.Contains(engine!.ExecutableName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(status.StrategyTag, Path.GetFileNameWithoutExtension(strategy.FileName), StringComparison.OrdinalIgnoreCase);
            if (status.IsRunning && status.IsAuto && imageMatches && ServiceManager.IsEngineProcessRunning()) return;
            if (status.Installed && status.StateCode == ServiceManager.SERVICE_STOPPED && status.IsAuto && imageMatches)
            {
                var started = await Service.StartAndWaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
                if (started.Ok && ServiceManager.IsEngineProcessRunning())
                {
                    _log.Info("АВТОЗАПУСК", $"Служба была остановлена — запущена автоматически: {strategy.FileName}");
                    StateChanged?.Invoke();
                    return;
                }
            }
            _log.Info("АВТОЗАПУСК", $"Применяю выбранную стратегию как автоматическую службу: {strategy.FileName}");
            var res = await InstallCoreAsync(strategy, persist: false, autoStart: true).ConfigureAwait(false);
            if (res.Ok)
            {
                Settings.ServiceAutoStart = true;
                _store.Save(Settings);
            }
        }
        catch (Exception ex) { _log.Error("АВТОЗАПУСК", "Не удалось проверить службу: " + ex.Message); }
        finally { Gate.Release(); }
    }

    public async Task<OperationResult> SetAutoStartAsync(bool enabled, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Settings.ServiceAutoStart = enabled;
            var st = Service.GetStatus();
            if (st.Installed) Service.SetStartType(enabled);
            _store.Save(Settings);
            _log.Info("СЛУЖБА", enabled ? "Автозапуск службы при загрузке Windows включён." : "Автозапуск службы при загрузке Windows отключён.");
            if (enabled && !GetPauseInfo().IsActive && (!st.IsRunning || !st.IsAuto || !IsOurImage(st.ImagePath)))
            {
                var (s, _) = ResolveActive();
                if (s is not null)
                {
                    var r = await InstallCoreAsync(s, persist: false, autoStart: true, ct).ConfigureAwait(false);
                    if (!r.Ok) { Settings.ServiceAutoStart = false; _store.Save(Settings); return r; }
                }
            }
            StateChanged?.Invoke();
            return OperationResult.Good();
        }
        finally { Gate.Release(); }
    }
}
