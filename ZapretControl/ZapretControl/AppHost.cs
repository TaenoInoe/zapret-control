namespace ZapretControl;

/// <summary>Composition root shared by all views. UI stays deliberately thin: every action is in Core.</summary>
public sealed class AppHost
{
    public const string AppName = "Zapret Control Panel";
    public const string AppVersion = "3.19.0";
    public AppPaths Paths { get; }
    public LogService Log { get; }
    public EngineProvisioner Provisioner { get; }
    public EngineCatalog Catalog { get; }
    public SettingsStore Store { get; }
    public BypassController Bypass { get; }
    public TargetProbeService Probe { get; }
    public DiagnosticsService Diagnostics { get; }
    public DnsService Dns { get; }
    public UpdateService Updates { get; }
    public AutotuneService Autotune { get; }
    public ListManager Lists { get; }
    public SecretStore Secrets { get; }
    public EngineOptionsService KernelOptions { get; }
    public SelfUpdateService SelfUpdates { get; }
    public TgWsProxyService TgWsProxy { get; }
    public NetworkContextService NetworkContext { get; }
    public ConnectionHistoryService History { get; }
    public SupportReportService SupportReport { get; }
    public BackupService Backups { get; }
    public string StartupWarning { get; private set; } = "";

    public AppHost()
    {
        Paths = new AppPaths();
        Paths.EnsureDirectories();
        Log = new LogService(Paths.LogsDir);
        Provisioner = new EngineProvisioner(Paths, Log);
        try { Provisioner.EnsureInstalled(); }
        catch (Exception ex) { StartupWarning = "Не удалось подготовить ядра: " + ex.Message; Log.Error("ЯДРО", StartupWarning); }
        Lists = new ListManager(Paths, Log);
        try { Lists.EnsureUserFiles(Provisioner.GetEngines()); }
        catch (Exception ex) { Log.Warn("СПИСКИ", "Не удалось подготовить пользовательские списки: " + ex.Message); }
        Store = new SettingsStore(Paths, Log);
        Catalog = new EngineCatalog(Provisioner);
        Bypass = new BypassController(Paths, Log, Store, Provisioner, Catalog);
        Probe = new TargetProbeService();
        Diagnostics = new DiagnosticsService(Probe);
        Dns = new DnsService(Log);
        Updates = new UpdateService();
        Autotune = new AutotuneService(Log, Bypass, Probe, Catalog);
        Secrets = new SecretStore(Paths.ControlDir, Log);
        KernelOptions = new EngineOptionsService(Log);
        SelfUpdates = new SelfUpdateService(Paths, Log);
        TgWsProxy = new TgWsProxyService(Paths, Log);
        NetworkContext = new NetworkContextService(Log);
        History = new ConnectionHistoryService(Paths, Log);
        try { TgWsProxy.EnsureInstalled(); }
        catch (Exception ex) { Log.Error("TELEGRAM", "Не удалось подготовить встроенный tg-ws-proxy: " + ex.Message); }
        SupportReport = new SupportReportService(Paths, Log, Bypass, Dns, Diagnostics, KernelOptions, AppVersion, TgWsProxy);
        Backups = new BackupService(Paths, Log);
    }
}
