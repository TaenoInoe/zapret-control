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
    public string ModeLabel => Running ? (ServiceRunning ? "Служба Windows" : "Автономный процесс") : "Остановлен";
}

public sealed class BypassController
{
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private readonly SettingsStore _store;
    private readonly EngineProvisioner _provisioner;
    private readonly EngineCatalog _catalog;

    public ServiceManager Service { get; } = new();
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public AppSettings Settings { get; }
    public event Action? StateChanged;

    public BypassController(AppPaths paths, LogService log, SettingsStore store, EngineProvisioner provisioner, EngineCatalog catalog)
    {
        _paths = paths;
        _log = log;
        _store = store;
        _provisioner = provisioner;
        _catalog = catalog;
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
        return new BypassStatus
        {
            Running = st.IsRunning || procs.Count > 0,
            ServiceRunning = st.IsRunning,
            ServiceInstalled = st.Installed,
            ServiceAuto = st.IsAuto,
            ServiceState = st.State,
            ImagePath = st.ImagePath,
            StrategyTag = st.StrategyTag,
            EngineProcesses = procs,
            IsManagedByUs = managed,
        };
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
                _store.Save(Settings);
            }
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
            if (res.Ok) _log.Info("ОБХОД", "Обход остановлен вручную.");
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
            if (enabled && (!st.IsRunning || !st.IsAuto || !IsOurImage(st.ImagePath)))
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
