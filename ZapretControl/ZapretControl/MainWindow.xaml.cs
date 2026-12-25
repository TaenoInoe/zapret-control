using System.ComponentModel;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ZapretControl.Services;
using ZapretControl.Views;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ZapretControl;

public partial class MainWindow : Window
{
    private static readonly string[] NavOrder = { "overview", "strategies", "lists", "autotune", "telegram", "networks", "history", "dns", "journal", "updates", "diagnostics", "settings", "about" };
    private static readonly Dictionary<Key, string> NumberShortcuts = new()
    {
        [Key.D1] = "overview", [Key.D2] = "strategies", [Key.D3] = "lists", [Key.D4] = "autotune", [Key.D5] = "telegram",
        [Key.D6] = "networks", [Key.D7] = "history", [Key.D8] = "dns", [Key.D9] = "diagnostics", [Key.D0] = "settings",
        [Key.NumPad1] = "overview", [Key.NumPad2] = "strategies", [Key.NumPad3] = "lists", [Key.NumPad4] = "autotune", [Key.NumPad5] = "telegram",
        [Key.NumPad6] = "networks", [Key.NumPad7] = "history", [Key.NumPad8] = "dns", [Key.NumPad9] = "diagnostics", [Key.NumPad0] = "settings",
    };
    private readonly AppHost _host;
    private readonly string[] _args;
    private readonly Dictionary<string, FrameworkElement> _pages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RadioButton> _nav = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _titles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["overview"] = "ОБЗОР", ["strategies"] = "СТРАТЕГИИ", ["autotune"] = "АВТОПОДБОР",
        ["lists"] = "СПИСКИ САЙТОВ", ["telegram"] = "TELEGRAM-ПРОКСИ", ["networks"] = "СЕТЕВЫЕ ПРОФИЛИ", ["history"] = "ИСТОРИЯ СОЕДИНЕНИЯ", ["dns"] = "DNS И СЕТЬ", ["journal"] = "ЖУРНАЛ", ["updates"] = "ОБНОВЛЕНИЯ", ["diagnostics"] = "ДИАГНОСТИКА",
        ["settings"] = "НАСТРОЙКИ", ["about"] = "О ПРИЛОЖЕНИИ",
    };
    private readonly OverviewView _overview;
    private readonly AutotuneView _autotune;
    private readonly DnsView _dns;
    private readonly SettingsView _settings;
    private DispatcherTimer? _poll;
    private Forms.NotifyIcon? _tray;
    private TrayIconLease? _trayIconLease;
    private string _trayIconKey = "";
    private TrayPopup? _trayPopup;
    private bool _trayBusyBypass;
    private bool _trayBusyDns;
    private bool _trayBusyProxy;
    private bool _trayDnsRefreshing;
    private DnsStatus? _trayDnsStatus;
    private string _trayNotice = "";
    private string _trayNoticeBrushKey = "Brush.Muted";
    private string _currentPage = "overview";
    private string? _captureDir;
    private bool _captureMode;
    private bool _initialized;
    private bool _initializing;
    private bool _exiting;
    private bool _explicitExit;
    private bool _hiding;
    private bool _navigating;
    private bool _admin;
    private DispatcherTimer? _watchdogTimer;
    private readonly AvailabilityWatchdogPolicy _watchdogPolicy = new();
    private bool _watchdogBusy;
    private bool _watchdogFirstTick;
    private bool _pauseResumeBusy;
    private readonly TgProxyWatchdogPolicy _tgProxyWatchdogPolicy = new();
    private bool _tgProxyWatchdogBusy;
    private bool _tgProxyWatchdogWasEnabled;
    private int _tgWatchdogSeenStops;
    private DateTime? _tgWatchdogUnhealthySinceUtc;
    private NetworkContext? _networkContext;
    private bool _networkProbeBusy;
    private bool _networkProfileApplyBusy;
    private DateTime _lastNetworkProbeUtc = DateTime.MinValue;
    private volatile bool _networkProbeDirty = true;
    private string _networkHandledKey = "";
    private bool _networkProfilesWasEnabled;
    private NetworkProfilesView? _networkProfiles;
    private HistoryView? _history;
    private bool _historySampleBusy;
    private DateTime _nextHistorySampleUtc = DateTime.MinValue;

    public MainWindow(AppHost host, string[] args)
    {
        InitializeComponent();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(TopStatusText, System.Windows.Automation.AutomationLiveSetting.Polite);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(SideStatusTitle, System.Windows.Automation.AutomationLiveSetting.Polite);
        _host = host;
        _args = args;
        _captureDir = ArgValue("--capture-all");
        _captureMode = _captureDir is not null;
        _overview = new OverviewView(host);
        var strategies = new StrategiesView(host);
        var lists = new ListsView(host);
        _autotune = new AutotuneView(host);
        _dns = new DnsView(host);
        var journal = new JournalView(host);
        var telegram = new TelegramProxyView(host);
        var updates = new UpdatesView(host);
        var diagnostics = new DiagnosticsView(host);
        _networkProfiles = new NetworkProfilesView(host);
        _history = new HistoryView(host);
        _settings = new SettingsView(host);
        var about = new AboutView(host);
        _pages["overview"] = _overview; _pages["strategies"] = strategies; _pages["lists"] = lists; _pages["autotune"] = _autotune;
        _pages["dns"] = _dns; _pages["journal"] = journal; _pages["telegram"] = telegram; _pages["updates"] = updates; _pages["diagnostics"] = diagnostics; _pages["settings"] = _settings; _pages["about"] = about;
        _pages["networks"] = _networkProfiles;
        _pages["history"] = _history;
        _nav["overview"] = NavOverview; _nav["strategies"] = NavStrategies; _nav["lists"] = NavLists; _nav["autotune"] = NavAutotune;
        _nav["dns"] = NavDns; _nav["journal"] = NavJournal; _nav["telegram"] = NavTelegram; _nav["updates"] = NavUpdates; _nav["diagnostics"] = NavDiagnostics; _nav["settings"] = NavSettings; _nav["about"] = NavAbout;
        _nav["networks"] = NavNetworks;
        _nav["history"] = NavHistory;
        _networkProfiles.ApplyRequested += (profile, context) => { _ = ApplyNetworkProfileAsync(profile, context, manual: true); };
        _networkProfiles.ProfilesChanged += () => { _networkHandledKey = ""; _networkProbeDirty = true; _lastNetworkProbeUtc = DateTime.MinValue; };
        _overview.AutotuneRequested += () => Navigate("autotune");
        _overview.DnsRequested += () => Navigate("dns");
        _overview.JournalRequested += () => Navigate("journal");
        _autotune.StrategiesRequested += () => Navigate("strategies");
        _autotune.Finished += OnAutotuneFinished;
        try { _admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); } catch { }
        InitializeTray();
        _host.Bypass.StateChanged += OnBypassStateChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        AccentTheme.Changed += OnAccentChanged;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        StateChanged += MainWindow_StateChanged;
        string initial = ArgValue("--page") ?? "overview";
        Navigate(_pages.ContainsKey(initial) ? initial : "overview", activate: false);
        ApplyLanguage();
        _host.Log.Info("ПРИЛОЖЕНИЕ", $"Zapret Control Panel {AppHost.AppVersion} запущен.");
    }

    private string? ArgValue(string flag)
    {
        int i = Array.FindIndex(_args, a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < _args.Length ? _args[i + 1] : null;
    }

    private bool HasArg(string flag) => _args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    private void OnBypassStateChanged()
    {
        _nextHistorySampleUtc = DateTime.MinValue;
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(() => UpdateShell()));
    }

    private void OnAccentChanged()
    {
        if (!Dispatcher.HasShutdownStarted)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateShell();
                BottomMessage.Text = $"Цвет интерфейса · {AccentTheme.Current.Title}";
                BottomDot.Fill = Res("Brush.Accent");
            }));
        }
    }

    private void BtnAccent_Click(object sender, RoutedEventArgs e)
    {
        if (_exiting) return;
        var next = AccentTheme.Next(AccentTheme.Current);
        _host.Bypass.Settings.AccentColor = next.BaseHex;
        _host.Store.Save(_host.Bypass.Settings);
        AccentTheme.ApplyPalette(next);
        _host.Log.Info("ОФОРМЛЕНИЕ", $"Цвет интерфейса: {next.Title} ({next.BaseHex}).");
        BottomMessage.Text = $"Цвет интерфейса · {next.Title}";
        BottomDot.Fill = Res("Brush.Accent");
    }

    /// <summary>Localises the shell in place (navigation, breadcrumb, top/bottom status); UiTranslator handles page bodies and messages.</summary>
    private void ApplyLanguage()
    {
        Localizer.Use(_host.Bypass.Settings.UiLanguage);
        Title = Localizer.T("app.title");
        foreach (var pair in _nav)
        {
            if (pair.Value.Content is System.Windows.Controls.StackPanel panel && panel.Children.OfType<System.Windows.Controls.TextBlock>().FirstOrDefault() is { } label)
                label.Text = Localizer.T("nav." + pair.Key);
        }
        foreach (string key in _titles.Keys.ToList()) _titles[key] = Localizer.T(key);
        BtnLanguageText.Text = Localizer.IsEnglish ? "RU" : "EN";
        System.Windows.Automation.AutomationProperties.SetName(BtnLanguage, Localizer.IsEnglish ? "Switch interface language to Russian" : "Переключить язык интерфейса на английский");
        BtnLanguage.ToolTip = Localizer.T("lang.tip");
        TopPageName.Text = _titles.GetValueOrDefault(_currentPage, _currentPage.ToUpperInvariant());
        UpdateShell();
    }

    private void BtnLanguage_Click(object sender, RoutedEventArgs e)
    {
        var settings = _host.Bypass.Settings;
        settings.UiLanguage = Localizer.IsEnglish ? "ru" : "en";
        _host.Store.Save(settings);
        ApplyLanguage();
        _host.Log.Info("ЯЗЫК", Localizer.IsEnglish ? "Язык интерфейса переключён на English." : "Язык интерфейса переключён на русский.");
        BottomMessage.Text = Localizer.T("lang.restart");
    }

    private void Notify(int timeout, string title, string text, Forms.ToolTipIcon icon)
    {
        try { _tray?.ShowBalloonTip(timeout, UiTranslator.Message(title), UiTranslator.Message(text), icon); } catch { }
    }

    /// <summary>Keyboard access to every area without a mouse: F1 help, Ctrl+Tab / Ctrl+Shift+Tab linear navigation,
    /// Ctrl+1…9, Ctrl+0 direct pages and Alt+Left/Right previous/next. Text fields keep ordinary typing shortcuts.</summary>
    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.F1 && mods == ModifierKeys.None)
        {
            e.Handled = true;
            try { new WikiWindow { Owner = this }.ShowDialog(); }
            catch (Exception ex) { _host.Log.Error("СПРАВКА", "Не удалось открыть Wiki: " + ex.Message); }
            return;
        }
        if (mods == ModifierKeys.Control && key == Key.Tab) { e.Handled = true; CyclePage(1); return; }
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Tab) { e.Handled = true; CyclePage(-1); return; }
        if (mods == ModifierKeys.Control && NumberShortcuts.TryGetValue(key, out var page)) { e.Handled = true; Navigate(page); return; }
        if (mods == ModifierKeys.Alt && key == Key.Left) { e.Handled = true; CyclePage(-1); return; }
        if (mods == ModifierKeys.Alt && key == Key.Right) { e.Handled = true; CyclePage(1); }
    }

    private void CyclePage(int delta)
    {
        int index = Array.IndexOf(NavOrder, _currentPage);
        if (index < 0) index = 0;
        int next = ((index + delta) % NavOrder.Length + NavOrder.Length) % NavOrder.Length;
        Navigate(NavOrder[next]);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;
        _initializing = true;
        BottomMessage.Text = "Проверяю службу Windows…";
        try
        {
            if (!_captureMode)
            {
                bool hadTask = StartupRegistration.IsTaskRegistered();
                bool hadLegacyRun = StartupRegistration.HasLegacyRunValue();
                // Avoid launching PowerShell/task registration on every normal start: an existing task with the desired
                // setting needs no rewrite. Migrate legacy Run values or create/remove the task only when necessary.
                OperationResult reg = !StartupRegistration.NeedsRegistration(hadTask, _host.Bypass.Settings.StartWithWindows, hadLegacyRun)
                    ? OperationResult.Good("Задача автозапуска уже настроена.")
                    : StartupRegistration.SetEnabled(_host.Bypass.Settings.StartWithWindows, _host.Paths.ExePath);
                if (!reg.Ok) _host.Log.Warn("АВТОЗАПУСК", reg.Message);
                else if (_host.Bypass.Settings.StartWithWindows && (!hadTask || hadLegacyRun))
                    _host.Log.Success("АВТОЗАПУСК", $"Оболочка будет запускаться при входе задачей планировщика с повышенными правами. Устаревшая запись HKCU Run удалена: {hadLegacyRun}.");
            }
            await _host.Bypass.EnsureRunningAsync();
            UpdateShell();
            BottomMessage.Text = _host.Bypass.GetStatus().Running ? "Система готова · обход работает" : "Система готова · обход остановлен";
        }
        catch (Exception ex)
        {
            _host.Log.Error("ЗАПУСК", "Ошибка инициализации: " + ex.Message);
            BottomMessage.Text = "Ошибка инициализации — подробности в журнале";
            BottomDot.Fill = Res("Brush.Danger");
        }
        finally { _initializing = false; }
        if (_captureMode) { await RunCaptureAllAsync(); return; }
        UpdateShell();
        _ = ActivatePageAsync();
        _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _poll.Tick += (_, _) => PollStatus();
        _poll.Start();
        if (HasArg("--minimized") && _host.Bypass.Settings.StartMinimized) HideToTray();
        _ = CheckAppUpdatesInBackgroundAsync();
        _ = RecoverTelegramAutostartAsync();
        if (HasArg("--tray-preview")) _ = ShowTrayPreviewAsync();
    }

    private void PollStatus()
    {
        if (_exiting || !_initialized) return;
        _ = CheckPauseTimerAsync();
        _ = CheckTgProxyWatchdogAsync();
        _ = CheckNetworkProfilesAsync();
        _ = MaybeSampleConnectionQualityAsync();
        var st = _host.Bypass.GetStatus();
        UpdateShell(st);
        if (_pages[_currentPage] is OverviewView ov) ov.ApplyStatus(st);
        else if (_pages[_currentPage] is SettingsView sv) sv.UpdateLiveStatus();
        else if (_pages[_currentPage] is TelegramProxyView tv) tv.RefreshStatus();
        else if (_pages[_currentPage] is NetworkProfilesView nv) nv.RefreshLive();
        else if (_pages[_currentPage] is HistoryView hv) hv.RefreshLive();
        ConfigureWatchdog();
    }

    /// <summary>The dispatcher heartbeat notices an expired timed pause and resumes once. A reboot-bound pause expires on the next launch.</summary>
    private async Task CheckPauseTimerAsync()
    {
        if (_pauseResumeBusy || _exiting || _captureMode || !_initialized || _host.Bypass.Gate.CurrentCount == 0) return;
        var pause = _host.Bypass.GetPauseInfo();
        if (!pause.IsExpired) return;
        _pauseResumeBusy = true;
        try
        {
            var result = await _host.Bypass.ResumeExpiredPauseAsync();
            if (_exiting) return;
            UpdateShell();
            if (result.Ok)
            {
                BottomMessage.Text = "Пауза завершена · обход снова работает";
                BottomDot.Fill = Res("Brush.Ok");
                _host.History.AddEvent("pause", "Таймер паузы завершён — обход автоматически возобновлён.");
                _ = _overview.RefreshAfterResumeAsync();
                try { Notify(6000, "Пауза обхода завершена", "Таймер истёк — обход снова запущен автоматически.", Forms.ToolTipIcon.Info); } catch { }
            }
            else
            {
                BottomMessage.Text = "Не удалось возобновить обход после паузы — подробности в журнале";
                BottomDot.Fill = Res("Brush.Warn");
                try { Notify(7000, "Пауза обхода", "Не удалось автоматически возобновить обход. Откройте приложение и проверьте журнал.", Forms.ToolTipIcon.Warning); } catch { }
            }
        }
        finally { _pauseResumeBusy = false; }
    }

    /// <summary>Optional Telegram proxy watchdog. It runs on the existing two-second UI heartbeat while the shell is alive.
    /// An explicit Stop disables it; a crash or a process that does not open its TCP port is restarted by RestartAsync.
    /// At most three automatic restarts in ten minutes prevent an endless crash loop.</summary>
    private async Task CheckTgProxyWatchdogAsync()
    {
        if (_tgProxyWatchdogBusy || _exiting || _captureMode || !_initialized) return;
        var settings = _host.Bypass.Settings;
        if (!settings.TgProxyWatchdogEnabled)
        {
            if (_tgProxyWatchdogWasEnabled)
            {
                _tgProxyWatchdogWasEnabled = false;
                _tgProxyWatchdogPolicy.Reset();
                _tgWatchdogUnhealthySinceUtc = null;
            }
            return;
        }
        var proxy = _host.TgWsProxy.GetState();
        if (_host.TgWsProxy.RestartInProgress) { _tgWatchdogUnhealthySinceUtc = null; return; }
        if (!_tgProxyWatchdogWasEnabled)
        {
            _tgProxyWatchdogWasEnabled = true;
            _tgProxyWatchdogPolicy.Reset();
            _tgWatchdogSeenStops = _host.TgWsProxy.ManagedStopCount;
            _tgWatchdogUnhealthySinceUtc = null;
        }
        if (_tgWatchdogSeenStops != _host.TgWsProxy.ManagedStopCount)
        {
            _tgWatchdogSeenStops = _host.TgWsProxy.ManagedStopCount;
            _tgWatchdogUnhealthySinceUtc = null;
            if (!_host.TgWsProxy.LastManagedStopWasRestart)
            {
                DisableTgProxyWatchdog("Прокси остановлен вручную — сторож выключен и не будет запускать его снова.", "TELEGRAM", "Прокси остановлен вручную — сторож выключен и не будет запускать его снова.", "Прокси остановлен вручную. Сторож выключен и не станет запускать его снова.");
                return;
            }
        }
        if (proxy.ExternalInstanceRunning || !proxy.Installed || !proxy.ConfigOk || (!proxy.Running && proxy.PortBusyByOther))
        {
            _tgWatchdogUnhealthySinceUtc = null;
            return;
        }
        bool healthy = proxy.Running && proxy.Listening;
        if (healthy) { _tgWatchdogUnhealthySinceUtc = null; return; }
        var now = DateTime.UtcNow;
        if (_tgWatchdogUnhealthySinceUtc is null) { _tgWatchdogUnhealthySinceUtc = now; return; }
        if (now - _tgWatchdogUnhealthySinceUtc.Value < TimeSpan.FromSeconds(4)) return;

        var decision = _tgProxyWatchdogPolicy.Evaluate(enabled: true, healthy: false, externalInstance: false, now);
        if (decision == TgProxyWatchdogDecision.GiveUp)
        {
            DisableTgProxyWatchdog($"Сторож остановлен: {TgProxyWatchdogPolicy.MaxRestarts} автоперезапуска за 10 минут не восстановили прокси. Проверьте журнал модуля.", "TELEGRAM", $"Сторож остановлен: {TgProxyWatchdogPolicy.MaxRestarts} автоперезапуска за 10 минут не восстановили прокси — проверьте журнал модуля.", "Прокси не восстановился после трёх автоматических перезапусков за 10 минут. Сторож выключен, подробности в журнале.");
            return;
        }
        if (decision != TgProxyWatchdogDecision.Restart) return;

        _tgProxyWatchdogBusy = true;
        _tgProxyWatchdogPolicy.RecordRestart(now);
        int attempt = _tgProxyWatchdogPolicy.AttemptsWithinWindow(now);
        string missing = proxy.Running ? "процесс есть, но порт не слушается" : "процесс неожиданно завершился";
        _host.Log.Warn("TELEGRAM", $"Сторож Telegram-прокси: {missing}. Автоматический перезапуск {attempt}/{TgProxyWatchdogPolicy.MaxRestarts}…");
        try
        {
            var result = await _host.TgWsProxy.RestartAsync();
            now = DateTime.UtcNow;
            settings = _host.Bypass.Settings;
            settings.LastTgProxyWatchdogUtc = now;
            if (result.Ok)
            {
                var restored = _host.TgWsProxy.GetState();
                settings.LastTgProxyWatchdogResult = $"Восстановлен автоматически ({attempt}/{TgProxyWatchdogPolicy.MaxRestarts})";
                _host.Store.Save(settings);
                _host.Log.Success("TELEGRAM", $"Сторож Telegram-прокси: автоматически перезапущен · {restored.Endpoint} · PID {string.Join(",", restored.ProcessIds)}.");
                _host.History.AddEvent("telegram", "Сторож автоматически перезапустил Telegram-прокси после сбоя.");
                try { Notify(6000, "Telegram-прокси восстановлен", $"Прокси неожиданно остановился и был автоматически перезапущен сторожем ({attempt}/{TgProxyWatchdogPolicy.MaxRestarts}).", Forms.ToolTipIcon.Info); } catch { }
            }
            else
            {
                settings.LastTgProxyWatchdogResult = $"Перезапуск {attempt}/{TgProxyWatchdogPolicy.MaxRestarts} не удался: {result.Message}";
                _host.Store.Save(settings);
                _host.Log.Warn("TELEGRAM", $"Сторож Telegram-прокси: перезапуск {attempt}/{TgProxyWatchdogPolicy.MaxRestarts} не удался: {result.Message}");
            }
        }
        catch (Exception ex)
        {
            _host.Log.Error("TELEGRAM", "Ошибка сторожа Telegram-прокси: " + ex.Message);
            settings.LastTgProxyWatchdogUtc = DateTime.UtcNow;
            settings.LastTgProxyWatchdogResult = "Ошибка сторожа: " + ex.Message;
            _host.Store.Save(settings);
        }
        finally
        {
            _tgWatchdogUnhealthySinceUtc = DateTime.UtcNow;
            _tgProxyWatchdogBusy = false;
            if (!_exiting) UpdateShell();
        }
    }

    private void DisableTgProxyWatchdog(string result, string logTag, string logMessage, string notice)
    {
        var settings = _host.Bypass.Settings;
        settings.TgProxyWatchdogEnabled = false;
        settings.LastTgProxyWatchdogUtc = DateTime.UtcNow;
        settings.LastTgProxyWatchdogResult = result;
        _host.Store.Save(settings);
        _tgWatchdogUnhealthySinceUtc = null;
        _host.Log.Info(logTag, logMessage);
        _host.History.AddEvent("telegram", notice);
        try { Notify(7000, "Сторож Telegram-прокси", notice, Forms.ToolTipIcon.Warning); } catch { }
    }

    /// <summary>Periodic local-only connection quality samples. Runs while the GUI/tray is alive and bypass is not busy;
    /// writes a compact latency/availability row attributed to the active strategy. No data leaves this PC.</summary>
    private async Task MaybeSampleConnectionQualityAsync()
    {
        if (_historySampleBusy || _exiting || _captureMode || !_initialized) return;
        var settings = _host.Bypass.Settings;
        if (!settings.QualityHistoryEnabled) return;
        var now = DateTime.UtcNow;
        if (now < _nextHistorySampleUtc) return;
        if (_autotune.IsRunning || _pauseResumeBusy || _tgProxyWatchdogBusy || _networkProfileApplyBusy || _host.Bypass.Gate.CurrentCount == 0) return;
        int interval = Math.Clamp(settings.QualityHistoryIntervalMinutes, 1, 60);
        _nextHistorySampleUtc = now.AddMinutes(interval);
        var targets = settings.Targets.Where(t => t.IsEnabled).ToList();
        if (targets.Count == 0) return;
        _historySampleBusy = true;
        try
        {
            var status = _host.Bypass.GetStatus();
            var report = await _host.Diagnostics.RunAsync(targets, 4000);
            if (_exiting || report.Outcomes.Count == 0) return;
            var sample = new QualitySample
            {
                TimestampUtc = DateTime.UtcNow, BypassRunning = status.Running, EngineId = settings.ActiveEngineId, Strategy = settings.ActiveStrategy,
                NetworkLabel = _networkContext?.Label ?? "", Reachable = report.Outcomes.Count(o => o.Ok), Total = report.Outcomes.Count,
                Score = report.Score, MaxScore = report.MaxScore, LatencyMs = Math.Round(report.LatencyMs, 1),
            };
            _host.History.AddSample(sample);
        }
        catch (Exception ex) { _host.Log.Warn("ИСТОРИЯ", "Ошибка фонового замера качества: " + ex.Message); }
        finally { _historySampleBusy = false; }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e) => _networkProbeDirty = true;

    /// <summary>Active-network detection runs only on start, on NetworkAddressChanged or every 15 seconds as a fallback.
    /// A profile is applied once when entering its network. Unknown networks and a paused bypass never change settings.</summary>
    private async Task CheckNetworkProfilesAsync()
    {
        if (_networkProbeBusy || _exiting || _captureMode || !_initialized) return;
        var settings = _host.Bypass.Settings;
        if (!settings.NetworkProfilesEnabled)
        {
            _networkProfilesWasEnabled = false;
            return;
        }
        var now = DateTime.UtcNow;
        bool firstEnabledTick = !_networkProfilesWasEnabled;
        if (firstEnabledTick) { _networkProfilesWasEnabled = true; _networkHandledKey = ""; _networkProbeDirty = true; }
        if (!_networkProbeDirty && now - _lastNetworkProbeUtc < TimeSpan.FromSeconds(15)) return;
        _networkProbeBusy = true; _networkProbeDirty = false; _lastNetworkProbeUtc = now;
        try
        {
            _networkContext = await _host.NetworkContext.DetectAsync();
            _networkProfiles?.UpdateContext(_networkContext);
        }
        catch (Exception ex) { _host.Log.Warn("СЕТЬ", "Ошибка определения сети для профиля: " + ex.Message); }
        finally { _networkProbeBusy = false; }
        var context = _networkContext;
        if (context is null || context.Key == _networkHandledKey || _networkProfileApplyBusy) return;
        if (_autotune.IsRunning || _pauseResumeBusy || _tgProxyWatchdogBusy || _host.Bypass.Gate.CurrentCount == 0) { _networkProbeDirty = true; return; }
        _networkHandledKey = context.Key;
        var profile = NetworkProfilePolicy.Match(settings.NetworkProfiles, context.Key);
        if (profile is null)
        {
            settings.LastNetworkProfileUtc = DateTime.UtcNow;
            settings.LastNetworkProfileResult = $"Сеть «{context.Label}» не привязана к профилю — настройки не менялись.";
            _host.Store.Save(settings);
            _host.Log.Info("СЕТЬ", settings.LastNetworkProfileResult);
            return;
        }
        var pause = _host.Bypass.GetPauseInfo();
        if (pause.IsActive)
        {
            string skipped = "Обход на паузе — автоматическое применение отложено до следующей смены сети или ручного «Применить».";
            settings.LastNetworkProfileUtc = DateTime.UtcNow; settings.LastNetworkProfileResult = skipped;
            _host.Store.Save(settings);
            _host.Log.Info("СЕТЬ", $"Профиль «{profile.Name}» для «{context.Label}»: {skipped}");
            return;
        }
        await ApplyNetworkProfileAsync(profile, context, manual: false);
    }

    private async Task ApplyNetworkProfileAsync(NetworkProfile profile, NetworkContext? detected, bool manual)
    {
        if (_networkProfileApplyBusy || _exiting) return;
        var settings = _host.Bypass.Settings;
        var context = detected ?? _networkContext;
        if (context is null || !string.Equals(context.Key, profile.NetworkKey, StringComparison.OrdinalIgnoreCase))
        {
            string wrong = "Эта сеть сейчас не активна — профиль не применён.";
            settings.LastNetworkProfileUtc = DateTime.UtcNow; settings.LastNetworkProfileResult = wrong; _host.Store.Save(settings);
            if (manual) _networkProfiles?.ShowMessage(wrong, false);
            return;
        }
        if (_autotune.IsRunning || _host.Bypass.Gate.CurrentCount == 0) { _networkProfiles?.ShowMessage("Сейчас выполняется автоподбор или смена обхода — повторите после завершения.", false); return; }
        _networkProfileApplyBusy = true;
        var results = new List<string>(); bool allOk = true;
        string tag = manual ? "вручную" : "автоматически при входе в сеть";
        _host.Log.Info("СЕТЬ", $"Применяю профиль «{profile.Name}» для «{context.Label}» {tag}…");
        if (manual) _networkProfiles?.ShowMessage("Применяю профиль…", true);
        try
        {
            // DNS policy is explicit per profile. "keep" never touches system resolvers.
            string dnsMode = NetworkProfilePolicy.NormalizeDnsMode(profile.DnsMode);
            if (dnsMode == "preset")
            {
                var preset = DnsService.FindPreset(profile.DnsPresetId);
                if (preset is null) { results.Add("DNS: профиль не найден"); allOk = false; }
                else
                {
                    var r = await _host.Dns.ApplyPresetAsync(preset.Id, settings, _host.Store);
                    results.Add(r.Ok ? $"DNS: {preset.Title}" : "DNS: " + r.Message); if (!r.Ok) allOk = false;
                }
            }
            else if (dnsMode == "automatic")
            {
                var r = await _host.Dns.RestoreAutomaticAsync(settings, _host.Store);
                results.Add(r.Ok ? "DNS: автоматически" : "DNS: " + r.Message); if (!r.Ok) allOk = false;
            }
            // Telegram mode only manages our embedded proxy. An external instance is never stopped or restarted.
            string tgMode = NetworkProfilePolicy.NormalizeTelegramMode(profile.TelegramMode);
            if (tgMode != "keep")
            {
                var tg = _host.TgWsProxy.GetState();
                if (tg.ExternalInstanceRunning) { results.Add("Telegram: внешний экземпляр не трогаю"); if (tgMode == "start") allOk = false; }
                else if (tgMode == "start")
                {
                    if (tg.Running && tg.Listening) results.Add("Telegram: уже работает");
                    else { var r = await _host.TgWsProxy.StartAsync(); results.Add(r.Ok ? "Telegram: запущен" : "Telegram: " + r.Message); if (!r.Ok) allOk = false; }
                }
                else if (tgMode == "stop")
                {
                    if (!tg.Running) results.Add("Telegram: уже остановлен");
                    else { var r = await _host.TgWsProxy.StopAsync(); results.Add(r.Ok ? "Telegram: остановлен" : "Telegram: " + r.Message); if (!r.Ok) allOk = false; }
                }
            }
            var strategy = _host.Bypass.ScanStrategies().FirstOrDefault(s => s.EngineId == profile.EngineId && s.FileName.Equals(profile.StrategyFileName, StringComparison.OrdinalIgnoreCase));
            if (strategy is null) { results.Add("обход: выбранная стратегия больше не найдена"); allOk = false; }
            else
            {
                bool already = settings.ActiveEngineId == strategy.EngineId && settings.ActiveStrategy.Equals(strategy.FileName, StringComparison.OrdinalIgnoreCase) && _host.Bypass.GetStatus().Running;
                if (already) results.Add("обход: стратегия уже активна");
                else
                {
                    var r = await _host.Bypass.StartAsync(strategy, persist: true, autoStart: settings.ServiceAutoStart);
                    results.Add(r.Ok ? $"обход: {strategy.FileName}" : "обход: " + r.Message); if (!r.Ok) allOk = false;
                }
            }
            string summary = string.Join(" · ", results);
            profile.LastAppliedUtc = DateTime.UtcNow; profile.LastResult = summary;
            settings.LastNetworkProfileUtc = DateTime.UtcNow; settings.LastNetworkProfileResult = summary;
            _networkHandledKey = context.Key;
            _host.Store.Save(settings);
            if (allOk) _host.Log.Success("СЕТЬ", $"Профиль «{profile.Name}» применён: {summary}.");
            else _host.Log.Warn("СЕТЬ", $"Профиль «{profile.Name}» применён с замечаниями: {summary}.");
            _host.History.AddEvent("network", $"Профиль «{profile.Name}» для «{context.Label}»: {summary}.");
            if (manual) _networkProfiles?.ShowMessage(summary, allOk);
            try { if (!manual) Notify(6500, allOk ? "Профиль сети применён" : "Профиль сети применён частично", $"«{context.Label}» → {profile.Name}: {summary}", allOk ? Forms.ToolTipIcon.Info : Forms.ToolTipIcon.Warning); } catch { }
        }
        catch (Exception ex) { _host.Log.Error("СЕТЬ", "Ошибка применения сетевого профиля: " + ex.Message); _networkProfiles?.ShowMessage("Ошибка: " + ex.Message, false); }
        finally { _networkProfileApplyBusy = false; UpdateShell(); }
    }

    /// <summary>The bypass availability watchdog is strictly opt-in. It runs only while this desktop process is alive.</summary>
    private void ConfigureWatchdog()
    {
        if (_exiting || !_initialized || _captureMode) return;
        bool enabled = _host.Bypass.Settings.WatchdogEnabled;
        if (!enabled)
        {
            if (_watchdogTimer is not null) { _watchdogTimer.Stop(); _watchdogTimer = null; _watchdogPolicy.Reset(); }
            return;
        }
        if (_watchdogTimer is not null) return;
        _watchdogPolicy.Reset();
        _watchdogFirstTick = true;
        _watchdogTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _watchdogTimer.Tick += async (_, _) => await RunWatchdogCheckAsync();
        _watchdogTimer.Start();
    }

    private void NotifyWatchdog(string title, string message, Forms.ToolTipIcon icon)
    {
        try { Notify(7000, title, message, icon); } catch { }
    }

    private async Task RunWatchdogCheckAsync()
    {
        if (_watchdogBusy || _exiting || !_host.Bypass.Settings.WatchdogEnabled) return;
        if (_autotune.IsRunning || _host.Bypass.Gate.CurrentCount == 0) return;
        _watchdogBusy = true;
        try
        {
            var settings = _host.Bypass.Settings;
            var status = _host.Bypass.GetStatus();
            var (active, engine) = _host.Bypass.ResolveActive();
            if (!status.Running || active is null)
            {
                _watchdogPolicy.Reset();
                settings.LastWatchdogResult = "Обход остановлен — проверка не требуется";
                return;
            }
            var targets = settings.Targets.Where(t => t.IsEnabled).ToList();
            if (targets.Count == 0) { settings.LastWatchdogResult = "Нет включённых целей для наблюдения"; return; }
            settings.LastWatchdogCheckUtc = DateTime.UtcNow;
            settings.LastWatchdogResult = "Проверка доступности…";
            ReportWatchdogUi();
            var report = await _host.Diagnostics.RunAsync(targets, 4000);
            if (_exiting || !settings.WatchdogEnabled) return;
            if (_autotune.IsRunning || _host.Bypass.Gate.CurrentCount == 0) return;
            string activeKey = $"{active.EngineId}|{active.FileName}";
            string goodKey = $"{settings.WatchdogGoodEngineId}|{settings.WatchdogGoodStrategy}";
            if (string.IsNullOrEmpty(settings.WatchdogGoodEngineId) || string.IsNullOrEmpty(settings.WatchdogGoodStrategy)) goodKey = "";
            int percent = report.MaxScore > 0 ? (int)Math.Round(report.Score * 100.0 / report.MaxScore) : 0;
            bool healthy = report.MaxScore > 0 && percent >= settings.WatchdogMinScorePercent;
            string score = $"{report.Score}/{report.MaxScore} ({percent}%)";
            var decision = _watchdogPolicy.Evaluate(status.Running, healthy, activeKey, goodKey);
            switch (decision)
            {
                case WatchdogDecision.Healthy:
                    settings.LastWatchdogResult = $"Норма · {score}";
                    if (!string.Equals(goodKey, activeKey, StringComparison.OrdinalIgnoreCase))
                    {
                        settings.WatchdogGoodEngineId = active.EngineId; settings.WatchdogGoodStrategy = active.FileName; settings.WatchdogGoodSinceUtc = DateTime.UtcNow;
                        _host.Log.Success("СТОРОЖ", $"Стратегия подтверждена как рабочая: {active.FileName} · {engine?.DisplayVersion} · доступность {score}. Она станет точкой возврата при деградации новой стратегии.");
                    }
                    break;
                case WatchdogDecision.Suspicious:
                    settings.LastWatchdogResult = $"Подозрение · {score} · следующая проверка подтвердит или вернёт рабочую стратегию";
                    _host.Log.Warn("СТОРОЖ", $"Доступность ниже порога {settings.WatchdogMinScorePercent}%: {score} ({active.FileName}). Жду следующую проверку, чтобы исключить случайный сбой.");
                    break;
                case WatchdogDecision.Recover:
                    string goodEngine = settings.WatchdogGoodEngineId, goodStrategy = settings.WatchdogGoodStrategy;
                    var fallback = _host.Bypass.ScanStrategies().FirstOrDefault(s => s.EngineId.Equals(goodEngine, StringComparison.OrdinalIgnoreCase) && s.FileName.Equals(goodStrategy, StringComparison.OrdinalIgnoreCase));
                    if (fallback is null)
                    {
                        settings.LastWatchdogResult = $"Тревога · {score} · сохранённая рабочая стратегия не найдена";
                        _host.Log.Warn("СТОРОЖ", $"Стратегия {active.FileName} не прошла проверку ({score}), но сохранённая рабочая {goodStrategy} не найдена. Нужен ручной автоподбор.");
                        NotifyWatchdog("Сторож доступности", "Обход не проходит проверку. Сохранённая рабочая стратегия не найдена — запустите автоподбор.", Forms.ToolTipIcon.Warning);
                        break;
                    }
                    _host.Log.Warn("СТОРОЖ", $"Стратегия {active.FileName} второй раз подряд ниже порога: {score}. Возвращаю подтверждённую рабочую {fallback.FileName}.");
                    settings.LastWatchdogResult = $"Возвращаю рабочую стратегию {fallback.FileName}…";
                    ReportWatchdogUi();
                    var recovered = await _host.Bypass.StartAsync(fallback, persist: true, autoStart: settings.ServiceAutoStart);
                    _watchdogPolicy.Reset();
                    if (recovered.Ok)
                    {
                        settings.LastWatchdogResult = $"Автовозврат выполнен · снова работает {fallback.FileName}. Проверка: {score}";
                        _host.Log.Success("СТОРОЖ", $"Автоматически возвращена последняя подтверждённо рабочая стратегия {fallback.FileName} ({fallback.EngineName} {fallback.EngineVersion}).");
                        NotifyWatchdog("Сторож доступности", $"Новая стратегия не прошла проверку. Возвращена рабочая стратегия: {fallback.DisplayName}.", Forms.ToolTipIcon.Info);
                        BottomMessage.Text = $"Сторож вернул рабочую стратегию · {fallback.DisplayName}";
                    }
                    else
                    {
                        settings.LastWatchdogResult = $"Не удалось вернуть {fallback.FileName}: {recovered.Message}";
                        _host.Log.Error("СТОРОЖ", "Автовозврат не удался: " + recovered.Message);
                        NotifyWatchdog("Сторож доступности", "Не удалось вернуть рабочую стратегию. Откройте журнал и запустите автоподбор.", Forms.ToolTipIcon.Error);
                    }
                    UpdateShell();
                    break;
                case WatchdogDecision.Alert:
                    settings.LastWatchdogResult = $"Тревога · {score} · доступность ниже {settings.WatchdogMinScorePercent}%. Нужен автоподбор или проверка сети";
                    _host.Log.Warn("СТОРОЖ", $"Доступность ниже порога второй раз подряд: {score}. Автовозврат невозможен: текущая стратегия совпадает с последней рабочей или рабочая ещё не записана. Рекомендован автоподбор.");
                    NotifyWatchdog("Сторож доступности", $"Цели обхода отвечают только на {percent}%. Текущая стратегия не проходит порог {settings.WatchdogMinScorePercent}%. Запустите автоподбор.", Forms.ToolTipIcon.Warning);
                    BottomMessage.Text = $"Сторож: доступность {percent}% · рекомендуется автоподбор";
                    BottomDot.Fill = Res("Brush.Warn");
                    break;
            }
            _host.Store.Save(settings);
            ReportWatchdogUi();
        }
        catch (Exception ex) { _host.Log.Error("СТОРОЖ", "Ошибка проверки доступности: " + ex.Message); }
        finally
        {
            _watchdogBusy = false;
            if (_watchdogFirstTick) { _watchdogFirstTick = false; if (_watchdogTimer is not null) _watchdogTimer.Interval = TimeSpan.FromMinutes(Math.Clamp(_host.Bypass.Settings.WatchdogIntervalMinutes, 1, 120)); }
        }
    }

    private void ReportWatchdogUi()
    {
        try { _settings.UpdateWatchdogUi(); } catch { }
    }

    /// <summary>Once a day, anonymously for a public channel or with the user's optional token for a private one. Never blocks startup or throws into the UI.</summary>
    private async Task CheckAppUpdatesInBackgroundAsync()
    {
        try
        {
            var settings = _host.Bypass.Settings;
            if (!settings.CheckAppUpdates || !SelfUpdateService.IsValidRepo(settings.UpdateRepo)) return;
            if (settings.LastAppUpdateCheckUtc is DateTime last && DateTime.UtcNow - last < TimeSpan.FromHours(24)) return;
            string token = _host.Secrets.LoadToken();
        await Task.Delay(5000);
            var info = await _host.SelfUpdates.CheckAsync(settings.UpdateRepo, token, settings.IncludePrereleaseUpdates, AppHost.AppVersion);
            settings.LastAppUpdateCheckUtc = DateTime.UtcNow;
            _host.Store.Save(settings);
            if (!info.Ok) { _host.Log.Warn("ОБНОВЛЕНИЯ", "Фоновая проверка: " + info.Message); return; }
            if (!info.HasUpdate) return;
            _host.Log.Success("ОБНОВЛЕНИЯ", $"Фоновая проверка нашла подписанное обновление {info.LatestVersion}.");
            if (_tray is not null)
            Notify(6000, "Доступно обновление Zapret Control Panel", $"Версия {info.LatestVersion} уже доступна. Откройте раздел «Обновления», чтобы установить.", Forms.ToolTipIcon.Info);
        }
        catch (Exception ex) { _host.Log.Warn("ОБНОВЛЕНИЯ", "Фоновая проверка обновлений: " + ex.Message); }
    }

    /// <summary>
    /// HKCU Run launches the official tg-ws-proxy directly. If Windows/upstream missed that start,
    /// the autostarting shell instance (--minimized) heals it after Tailscale is ready. Never runs
    /// for a normal manual window start and never when the user disabled proxy autostart.
    /// </summary>
    private async Task RecoverTelegramAutostartAsync()
    {
        try
        {
            if (_captureMode || !HasArg("--minimized") || !TgWsProxyService.IsAutostartRegistered()) return;
            var state = _host.TgWsProxy.GetState();
            if (state.Running || state.ExternalInstanceRunning) return;
            _host.Log.Info("TELEGRAM", "Резервный автозапуск: прокси ещё не работает после входа в Windows — запускаю из оболочки.");
            for (int i = 0; i < 30 && !_exiting; i++)
            {
                state = _host.TgWsProxy.GetState();
                if (state.Running) return;
                if (!state.TailscaleAccessEnabled || state.TailscaleRunning)
                {
                    var r = await _host.TgWsProxy.StartAsync();
                    if (r.Ok)
                    {
                        _host.Log.Success("TELEGRAM", $"Резервный автозапуск сработал: {state.Endpoint}, PID {string.Join(",", _host.TgWsProxy.GetState().ProcessIds)}.");
                        return;
                    }
                }
                await Task.Delay(2000);
            }
            if (!_exiting) _host.Log.Warn("TELEGRAM", "Резервный автозапуск не смог поднять tg-ws-proxy. Проверьте журнал модуля и настройку «Запускать вместе с Windows».");
        }
        catch (Exception ex) { _host.Log.Warn("TELEGRAM", "Ошибка резервного автозапуска: " + ex.Message); }
    }

    /// <summary>Called by the updater after the detached installer helper has been launched.</summary>
    public async Task ExitForUpdateAsync()
    {
        if (_exiting) return;
        _exiting = true;
        _poll?.Stop();
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        try
        {
            if (_autotune.IsRunning) { _autotune.RequestCancel(); await _autotune.WaitForIdleAsync(15000); }
            _host.Log.Info("ПРИЛОЖЕНИЕ", $"Закрытие для установки обновления (текущая версия {AppHost.AppVersion}). Служба обхода продолжает работать.");
        }
        catch { }
        DisposeTray();
        _explicitExit = true;
        try { Close(); } catch { }
        Application.Current.Shutdown(0);
    }

    private void UpdateShell() => UpdateShell(_host.Bypass.GetStatus());

    private void UpdateShell(BypassStatus st)
    {
        var settings = _host.Bypass.Settings;
        var (strategy, engine) = _host.Bypass.ResolveActive();
        string strat = strategy?.FileName ?? settings.ActiveStrategy;
        bool on = st.Running;
        bool paused = !on && st.Pause.IsActive;
        string pausedLabel = st.Pause.Mode == BypassPauseMode.UntilReboot ? Localizer.T("status.pausedReboot") : Localizer.T("status.pausedUntil", st.Pause.ResumeAtLocalLabel);
        string shellStatus = on ? (st.ServiceRunning ? Localizer.T("status.working") : Localizer.T("status.external")) : paused ? pausedLabel : Localizer.T("status.stopped");
        string shellBrush = on ? "Brush.Accent" : paused ? "Brush.Warn" : "Brush.Muted";
        TopStatusDot.Fill = Res(shellBrush);
        TopStatusText.Text = shellStatus;
        TopStatusPill.Background = Res(on ? "Brush.AccentSoft" : "Brush.Surface");
        TopStatusPill.BorderBrush = Res(on ? "Brush.AccentBorder" : paused ? "Brush.WarnSoft" : "Brush.Border");
        TopStatusText.Foreground = Res(shellBrush);
        SideStatusDot.Fill = Res(shellBrush);
        SideStatusTitle.Text = paused ? (st.Pause.Mode == BypassPauseMode.UntilReboot ? (Localizer.IsEnglish ? "Paused until restart" : "Пауза до перезагрузки") : pausedLabel) : shellStatus;
        SideStatusSub.Text = strat;
        bool autoOn = settings.ServiceAutoStart && st.ServiceRunning && st.ServiceAuto && st.IsManagedByUs;
        SideAutoText.Text = paused ? (settings.ServiceAutoStart ? Localizer.T("status.autoPaused") : Localizer.T("status.autoOff")) : autoOn ? Localizer.T("status.autoOn") : settings.ServiceAutoStart ? (on ? Localizer.T("status.autoOutside") : Localizer.T("status.autoStopped")) : Localizer.T("status.autoOff");
        SideAutoText.Foreground = Res((autoOn && !paused) ? "Brush.Ok" : settings.ServiceAutoStart ? "Brush.Warn" : "Brush.Muted");
        SideAutoIcon.Stroke = Res(autoOn ? "Brush.Ok" : "Brush.Muted");
        AdminPill.Background = Res(_admin ? "Brush.Surface" : "Brush.WarnSoft");
        AdminPill.BorderBrush = Res(_admin ? "Brush.Border" : "#5A4428");
        AdminPillText.Text = _admin ? Localizer.T("status.admin") : Localizer.T("status.notAdmin");
        AdminPillText.Foreground = Res(_admin ? "Brush.Ok" : "Brush.Warn");
        var engines = _host.Bypass.Engines;
        var modern = engines.FirstOrDefault(e => e.Kind == EngineKind.Modern && e.IsAvailable);
        var classic = engines.FirstOrDefault(e => e.Kind == EngineKind.Classic && e.IsAvailable);
        BottomEngineText.Text = Localizer.T("engine.line", modern?.Version ?? "—", classic?.Version ?? "—");
        BtnAccent.ToolTip = Localizer.T("tip.accent", AccentTheme.Current.Title);
        BottomDot.Fill = Res(on ? "Brush.Ok" : paused ? "Brush.Warn" : "Brush.Muted");
        if (!_initializing && !_exiting)
        {
            string msg = on ? Localizer.T("status.activeService") : paused ? pausedLabel : Localizer.T("status.stopped");
            if (BottomMessage.Text.StartsWith("Инициализация") || BottomMessage.Text.StartsWith("Проверяю") || BottomMessage.Text.StartsWith("Система готова") || BottomMessage.Text.StartsWith("Обход ") || BottomMessage.Text.StartsWith("Пауза ") || BottomMessage.Text.StartsWith("System ready") || BottomMessage.Text.StartsWith("Bypass ") || BottomMessage.Text.StartsWith("Pause ") || BottomMessage.Text.StartsWith("Shell "))
                BottomMessage.Text = msg;
        }
        UpdateTrayVisual(st);
        UpdateTrayPopupState(st);
    }

    private void InitializeTray()
    {
        try
        {
            _tray = new Forms.NotifyIcon { Text = "Zapret Control Panel", Visible = true };
            try { _trayIconLease = TrayIconFactory.Create(AccentTheme.Current, TrayVisualState.Stopped); _tray.Icon = _trayIconLease.Icon; _trayIconKey = AccentTheme.Current.BaseHex + "|Stopped"; }
            catch (Exception ex) { _host.Log.Warn("ТРЕЙ", "Тематический значок не построен, используется стандартный: " + ex.Message); _tray.Icon = LoadAppIcon(); }
            _tray.MouseUp += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Right) Dispatcher.BeginInvoke(new Action(ToggleTrayPopup));
            };
            _tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(RestoreFromTray));
            EnsureTrayPopup();
        }
        catch (Exception ex) { _host.Log.Warn("ТРЕЙ", "Иконка в трее недоступна: " + ex.Message); }
    }

    private void EnsureTrayPopup()
    {
        if (_trayPopup is not null) return;
        var popup = new TrayPopup();
        popup.OpenRequested += () => { popup.Hide(); RestoreFromTray(); };
        popup.AutotuneRequested += () => { popup.Hide(); RestoreFromTray(); Navigate("autotune"); };
        popup.ExitRequested += () => { popup.Hide(); _ = ExitAsync(); };
        popup.BypassToggleRequested += () => { _ = TrayToggleBypassAsync(); };
        popup.PauseRequested += duration => { _ = TrayPauseAsync(duration); };
        popup.PauseUntilRebootRequested += () => { _ = TrayPauseUntilRebootAsync(); };
        popup.DnsToggleRequested += on => { _ = TraySetDnsAsync(on); };
        popup.ProxyToggleRequested += on => { _ = TraySetProxyAsync(on); };
        popup.WatchdogToggleRequested += on => TraySetWatchdog(on);
        _trayPopup = popup;
    }

    /// <summary>Colours the tray icon from the active accent and adds service-state cues.</summary>
    private void UpdateTrayVisual(BypassStatus st)
    {
        if (_tray is null) return;
        var settings = _host.Bypass.Settings;
        bool alert = settings.WatchdogEnabled && settings.LastWatchdogResult.StartsWith("Тревога", StringComparison.Ordinal);
        var visual = TrayVisualPolicy.Resolve(st.Running, st.ServiceRunning, alert);
        string key = AccentTheme.Current.BaseHex + "|" + visual;
        if (!string.Equals(key, _trayIconKey, StringComparison.Ordinal) || _trayIconLease is null)
        {
            try
            {
                var lease = TrayIconFactory.Create(AccentTheme.Current, visual);
                var previous = _trayIconLease;
                _tray.Icon = lease.Icon; _trayIconLease = lease; _trayIconKey = key;
                previous?.Dispose();
            }
            catch (Exception ex) { _host.Log.Warn("ТРЕЙ", "Не удалось обновить тематический значок: " + ex.Message); if (_tray.Icon is null) _tray.Icon = LoadAppIcon(); }
        }
        var tg = _host.TgWsProxy.GetState();
        bool dnsOn = _trayDnsStatus is { IsManagedOnPc: true, MatchesPreset: true };
        string bypassTip = st.Running ? "обход работает" : st.Pause.IsActive ? (st.Pause.Mode == BypassPauseMode.UntilReboot ? "пауза до ребута" : $"пауза до {st.Pause.ResumeAtLocalLabel}") : "обход остановлен";
        string tip = $"Zapret Control Panel — {bypassTip} · DNS {(dnsOn ? "вкл" : "авто")} · TG-прокси {(tg.Running ? "вкл" : "выкл")}";
        _tray.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    private void UpdateTrayPopupState(BypassStatus st)
    {
        if (_trayPopup is null) return;
        var settings = _host.Bypass.Settings;
        var (strategy, engine) = _host.Bypass.ResolveActive();
        bool alert = settings.WatchdogEnabled && settings.LastWatchdogResult.StartsWith("Тревога", StringComparison.Ordinal);
        bool paused = !st.Running && st.Pause.IsActive;
        string status = st.Running ? (st.ServiceRunning ? "Обход работает" : "Обход вне службы") : paused ? (st.Pause.Mode == BypassPauseMode.UntilReboot ? "Пауза до перезагрузки Windows" : $"Пауза до {st.Pause.ResumeAtLocalLabel}") : "Обход остановлен";
        string statusBrush = st.Running ? (alert ? "Brush.Warn" : "Brush.Accent") : paused ? "Brush.Warn" : "Brush.Muted";
        string strategyLine = strategy is null ? settings.ActiveStrategy : $"{strategy.FileName} · {engine?.Name} {engine?.Version}";

        var dns = _trayDnsStatus;
        var preset = DnsService.FindPreset(settings.DnsPreset ?? "") ?? DnsService.Presets[0];
        bool dnsOn = dns is not null && dns.IsManagedOnPc && dns.MatchesPreset;
        string dnsText;
        if (_trayBusyDns) dnsText = "Применяю настройки…";
        else if (dns is null) dnsText = _trayDnsRefreshing ? "Проверяю настройки…" : "Состояние ещё не проверено";
        else if (dns.Adapters.Count == 0) dnsText = "Нет активного сетевого адаптера";
        else if (dnsOn) dnsText = $"{preset.Title} · DoH включён";
        else if (dns.IsManagedOnPc) dnsText = $"Другой DNS на ПК · включить {preset.Title}";
        else if (dns.Adapters.Any(a => a.IsStatic) && !dns.DohEnabled) dnsText = "DNS задан, DoH выключен";
        else dnsText = "Автоматически от роутера";

        var proxy = _host.TgWsProxy.GetState();
        string proxyText = _trayBusyProxy ? "Выполняю действие…"
            : proxy.ExternalInstanceRunning ? "Внешний экземпляр · управляйте из его трея"
            : proxy.Running ? (proxy.Listening ? $"Работает · {proxy.Endpoint}" : "Запускается…")
            : "Остановлен";
        string watchdogText = !settings.WatchdogEnabled ? "Выключен · проверки не выполняются"
            : string.IsNullOrWhiteSpace(settings.LastWatchdogResult) || settings.LastWatchdogResult == "Ожидание первой проверки" ? "Включён · ожидание первой проверки"
            : $"Включён · {settings.LastWatchdogResult}";
        _trayPopup.SetState(new TrayMenuState
        {
            BypassRunning = st.Running, BypassPaused = paused, BypassBusy = _trayBusyBypass, AutotuneRunning = _autotune.IsRunning,
            StatusText = status, StatusBrushKey = statusBrush, StrategyText = strategyLine,
            DnsOn = dnsOn, DnsEnabled = !_trayBusyDns && dns is not null && dns.Adapters.Count > 0, DnsSubtitle = dnsText,
            ProxyOn = proxy.Running, ProxyEnabled = !_trayBusyProxy && !proxy.ExternalInstanceRunning, ProxySubtitle = proxyText,
            WatchdogOn = settings.WatchdogEnabled, WatchdogSubtitle = watchdogText,
            Notice = _trayNotice, NoticeBrushKey = _trayNoticeBrushKey,
        });
    }

    private void ToggleTrayPopup()
    {
        if (_exiting) return;
        if (_trayPopup is { IsVisible: true }) { _trayPopup.Hide(); return; }
        ShowTrayPopup();
    }

    private void ShowTrayPopup(bool preview = false)
    {
        if (_exiting || _tray is null) return;
        EnsureTrayPopup();
        if (_trayPopup is null) return;
        _trayNotice = ""; _trayNoticeBrushKey = "Brush.Muted";
        _trayPopup.PreviewPinned = preview;
        _trayPopup.SetState(new TrayMenuState());
        UpdateTrayPopupState(_host.Bypass.GetStatus());
        if (preview)
        {
            var wa = SystemParameters.WorkArea;
            _trayPopup.Left = Math.Max(wa.Left + 8, wa.Right - _trayPopup.Width - 22);
            _trayPopup.Top = Math.Max(wa.Top + 8, wa.Bottom - 640);
            _trayPopup.Show(); _trayPopup.Activate();
        }
        else
        {
            var px = Forms.Cursor.Position;
            var wa = Forms.Screen.FromPoint(px).WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;
            _trayPopup.Show(); _trayPopup.UpdateLayout();
            double cursorX = px.X / sx, cursorY = px.Y / sy;
            double leftEdge = wa.Left / sx, topEdge = wa.Top / sy, right = wa.Right / sx, bottom = wa.Bottom / sy;
            double left = Math.Min(Math.Max(leftEdge + 8, cursorX - _trayPopup.ActualWidth + 18), right - _trayPopup.ActualWidth - 8);
            double top = Math.Min(Math.Max(topEdge + 8, cursorY - _trayPopup.ActualHeight - 10), bottom - _trayPopup.ActualHeight - 8);
            _trayPopup.Left = left; _trayPopup.Top = top;
            _trayPopup.Activate();
        }
        _ = RefreshTrayDnsAsync();
    }

    private async Task ShowTrayPreviewAsync()
    {
        await Task.Delay(1300);
        ShowTrayPopup(preview: true);
    }

    private async Task RefreshTrayDnsAsync()
    {
        if (_trayDnsRefreshing || _exiting) return;
        _trayDnsRefreshing = true;
        UpdateTrayPopupState(_host.Bypass.GetStatus());
        try
        {
            var settings = _host.Bypass.Settings;
            string id = DnsService.FindPreset(settings.DnsPreset ?? "")?.Id ?? DnsService.Presets[0].Id;
            _trayDnsStatus = await _host.Dns.QueryStatusAsync(id);
        }
        catch (Exception ex) { _host.Log.Warn("ТРЕЙ", "Не удалось прочитать статус DNS: " + ex.Message); }
        finally { _trayDnsRefreshing = false; if (!_exiting) UpdateShell(); }
    }

    private void SetTrayNotice(string text, string brushKey)
    {
        _trayNotice = text; _trayNoticeBrushKey = brushKey;
        UpdateTrayPopupState(_host.Bypass.GetStatus());
    }

    private async Task TrayToggleBypassAsync()
    {
        if (_trayBusyBypass || _exiting) return;
        _trayBusyBypass = true;
        SetTrayNotice("Выполняю действие с обходом…", "Brush.Muted");
        try
        {
            var settings = _host.Bypass.Settings;
            OperationResult r;
            var before = _host.Bypass.GetStatus();
            bool wasPaused = before.Pause.IsActive;
            if (before.Running)
            {
                r = await _host.Bypass.StopAsync();
                SetTrayNotice(r.Ok ? "Обход остановлен. Служба и автозапуск сохранены." : r.Message, r.Ok ? "Brush.Ok" : "Brush.Danger");
            }
            else
            {
                var (strategy, _) = _host.Bypass.ResolveActive();
                if (strategy is null) { r = OperationResult.Fail("Активная стратегия не найдена."); SetTrayNotice(r.Message, "Brush.Danger"); }
                else
                {
                    r = await _host.Bypass.StartAsync(strategy, true, settings.ServiceAutoStart);
                    SetTrayNotice(r.Ok ? (wasPaused ? $"Пауза снята · обход снова работает · {strategy.FileName}" : $"Обход запущен · {strategy.FileName}") : r.Message, r.Ok ? "Brush.Ok" : "Brush.Danger");
                    if (r.Ok && wasPaused) _ = _overview.RefreshAfterResumeAsync();
                }
            }
            if (!r.Ok) _host.Log.Warn("ТРЕЙ", "Действие с обходом: " + r.Message);
        }
        catch (Exception ex) { _host.Log.Error("ТРЕЙ", "Ошибка управления обходом: " + ex.Message); SetTrayNotice("Ошибка: " + ex.Message, "Brush.Danger"); }
    finally { _trayBusyBypass = false; UpdateShell(); }
    }

    private async Task TrayPauseAsync(TimeSpan duration)
    {
        if (_trayBusyBypass || _exiting) return;
        _trayBusyBypass = true;
        SetTrayNotice("Ставлю обход на паузу…", "Brush.Muted");
        try
        {
            var result = await _host.Bypass.PauseAsync(duration);
            if (result.Ok)
            {
                var pause = _host.Bypass.GetPauseInfo();
                bool windowsTask = pause.WindowsTaskScheduled;
                SetTrayNotice(windowsTask ? $"Пауза до {pause.ResumeAtLocalLabel} · автовозобновление запланировано в Windows" : $"Пауза до {pause.ResumeAtLocalLabel} · автовозобновление только при открытом приложении", windowsTask ? "Brush.Ok" : "Brush.Warn");
                try { Notify(windowsTask ? 7000 : 6000, "Обход приостановлен", windowsTask ? $"Пауза до {pause.ResumeAtLocalLabel}. Задание в планировщике Windows возобновит обход, даже если полностью закрыть Zapret Control Panel. Пользователь должен оставаться в системе." : $"Пауза до {pause.ResumeAtLocalLabel}. Задание Windows не зарегистрировано: обход возобновится автоматически, только пока приложение открыто или в трее.", windowsTask ? Forms.ToolTipIcon.Info : Forms.ToolTipIcon.Warning); } catch { }
            }
            else { SetTrayNotice(result.Message, "Brush.Danger"); _host.Log.Warn("ПАУЗА", "Не удалось поставить обход на паузу: " + result.Message); }
        }
        catch (Exception ex) { _host.Log.Error("ПАУЗА", "Ошибка паузы обхода: " + ex.Message); SetTrayNotice("Ошибка паузы: " + ex.Message, "Brush.Danger"); }
        finally { _trayBusyBypass = false; UpdateShell(); }
    }

    private async Task TrayPauseUntilRebootAsync()
    {
        if (_trayBusyBypass || _exiting) return;
        _trayBusyBypass = true;
        SetTrayNotice("Ставлю обход на паузу до перезагрузки…", "Brush.Muted");
        try
        {
            var result = await _host.Bypass.PauseUntilRebootAsync();
            if (result.Ok)
            {
                SetTrayNotice("Пауза до перезагрузки Windows · автозапуск службы сохранён", "Brush.Ok");
                try { Notify(7000, "Обход приостановлен", "Обход не будет запускаться до перезагрузки Windows. После входа в систему служба снова заработает и пауза завершится.", Forms.ToolTipIcon.Info); } catch { }
            }
            else { SetTrayNotice(result.Message, "Brush.Danger"); _host.Log.Warn("ПАУЗА", "Не удалось поставить обход на паузу до перезагрузки: " + result.Message); }
        }
        catch (Exception ex) { _host.Log.Error("ПАУЗА", "Ошибка паузы до перезагрузки: " + ex.Message); SetTrayNotice("Ошибка паузы: " + ex.Message, "Brush.Danger"); }
        finally { _trayBusyBypass = false; UpdateShell(); }
    }

    private async Task TraySetDnsAsync(bool enable)
    {
        if (_trayBusyDns || _exiting) return;
        _trayBusyDns = true;
        SetTrayNotice(enable ? "Включаю защищённый DNS…" : "Возвращаю автоматический DNS…", "Brush.Muted");
        try
        {
            var settings = _host.Bypass.Settings;
            var preset = DnsService.FindPreset(settings.DnsPreset ?? "") ?? DnsService.Presets[0];
            var r = enable ? await _host.Dns.ApplyPresetAsync(preset.Id, settings, _host.Store) : await _host.Dns.RestoreAutomaticAsync(settings, _host.Store);
            string statusId = DnsService.FindPreset(settings.DnsPreset ?? "")?.Id ?? DnsService.Presets[0].Id;
            _trayDnsStatus = await _host.Dns.QueryStatusAsync(statusId);
            SetTrayNotice(r.Ok ? (enable ? $"DNS {preset.Title} включён · DoH разрешён" : "DNS снова получается автоматически от роутера") : "DNS: " + r.Message, r.Ok ? "Brush.Ok" : "Brush.Danger");
            _ = _dns.OnShownAsync();
        }
        catch (Exception ex) { _host.Log.Error("ТРЕЙ", "Ошибка DNS из трея: " + ex.Message); SetTrayNotice("Ошибка DNS: " + ex.Message, "Brush.Danger"); }
        finally { _trayBusyDns = false; UpdateShell(); }
    }

    private async Task TraySetProxyAsync(bool enable)
    {
        if (_trayBusyProxy || _exiting) return;
        _trayBusyProxy = true;
        SetTrayNotice(enable ? "Запускаю Telegram-прокси…" : "Останавливаю Telegram-прокси…", "Brush.Muted");
        try
        {
            var before = _host.TgWsProxy.GetState();
            OperationResult r;
            if (enable) r = before.Running ? OperationResult.Good("Telegram-прокси уже работает.") : await _host.TgWsProxy.StartAsync();
            else r = !before.Running ? OperationResult.Good("Telegram-прокси уже остановлен.") : await _host.TgWsProxy.StopAsync();
            var now = _host.TgWsProxy.GetState();
            SetTrayNotice(r.Ok ? (enable ? (now.Running ? $"Telegram-прокси работает · {now.Endpoint}" : "Telegram-прокси запускается") : "Telegram-прокси остановлен") : "Telegram-прокси: " + r.Message, r.Ok ? "Brush.Ok" : "Brush.Danger");
            if (!r.Ok) _host.Log.Warn("ТРЕЙ", "Действие с Telegram-прокси: " + r.Message);
        }
        catch (Exception ex) { _host.Log.Error("ТРЕЙ", "Ошибка Telegram-прокси из трея: " + ex.Message); SetTrayNotice("Ошибка Telegram-прокси: " + ex.Message, "Brush.Danger"); }
        finally { _trayBusyProxy = false; UpdateShell(); }
    }

    private void TraySetWatchdog(bool enable)
    {
        var settings = _host.Bypass.Settings;
        settings.WatchdogEnabled = enable;
        settings.LastWatchdogCheckUtc = null;
        settings.LastWatchdogResult = enable ? "Ожидание первой проверки" : "Выключен";
        _host.Bypass.SaveSettings();
        _host.Log.Info("СТОРОЖ", enable ? "Сторож доступности включён пользователем из меню трея." : "Сторож доступности выключен пользователем из меню трея.");
        SetTrayNotice(enable ? "Сторож включён · первая проверка примерно через минуту" : "Сторож выключен · проверки не выполняются", enable ? "Brush.Ok" : "Brush.Muted");
        UpdateShell();
    }

    private static Drawing.Icon LoadAppIcon()
    {
        try
        {
            var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))?.Stream;
            if (stream is not null) return new Drawing.Icon(stream);
        }
        catch { }
        try { return Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? Drawing.SystemIcons.Application; }
        catch { return Drawing.SystemIcons.Application; }
    }

    private void DisposeTray()
    {
        try { _trayPopup?.Close(); } catch { }
        _trayPopup = null;
        try { if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); } } catch { }
        _tray = null;
        try { _trayIconLease?.Dispose(); } catch { }
        _trayIconLease = null;
        _trayIconKey = "";
    }

    private void Navigate(string key, bool activate = true)
    {
        if (!_pages.ContainsKey(key)) return;
        _currentPage = key;
        PageHost.Content = _pages[key];
        if (_nav.TryGetValue(key, out var button))
        {
            _navigating = true;
            try { button.IsChecked = true; } finally { _navigating = false; }
        }
        TopPageName.Text = _titles.GetValueOrDefault(key, key.ToUpperInvariant());
        if (activate && _initialized && !_initializing) _ = ActivatePageAsync();
    }

    private async Task ActivatePageAsync()
    {
        try
        {
            var page = _pages[_currentPage];
            Task task = page switch
            {
                OverviewView ov => ov.OnShownAsync(),
                StrategiesView sv => sv.OnShownAsync(),
                ListsView lv => lv.OnShownAsync(),
                AutotuneView av => av.OnShownAsync(),
                DnsView dv => dv.OnShownAsync(),
                JournalView jv => jv.OnShownAsync(),
                TelegramProxyView tgv => tgv.OnShownAsync(),
                NetworkProfilesView nv => nv.OnShownAsync(),
                HistoryView hv => hv.OnShownAsync(),
                UpdatesView uv => uv.OnShownAsync(),
                DiagnosticsView dgv => dgv.OnShownAsync(),
                SettingsView setv => setv.OnShownAsync(),
                AboutView abv => abv.OnShownAsync(),
                _ => Task.CompletedTask,
            };
            await task;
        }
        catch (Exception ex) { _host.Log.Error("ИНТЕРФЕЙС", "Ошибка обновления раздела: " + ex.Message); }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_navigating || _pages.Count == 0) return;
        if ((sender as FrameworkElement)?.Tag is string key) Navigate(key);
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnMaximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (_hiding || _exiting || !_initialized || _captureMode) return;
        if (WindowState == WindowState.Minimized && _host.Bypass.Settings.MinimizeToTray) Dispatcher.BeginInvoke(new Action(HideToTray));
    }

    private void HideToTray()
    {
        if (_hiding || _exiting) return;
        _hiding = true;
        try
        {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ShowInTaskbar = false;
        Hide();
        Opacity = 1;
        }
        finally { _hiding = false; }
    }

    public void RestoreFromTray()
    {
        if (_exiting) return;
        if (!IsVisible) { ShowInTaskbar = true; Show(); }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; Topmost = false;
        Focus();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_explicitExit || _captureMode) return;
        e.Cancel = true;
        if (_host.Bypass.Settings.CloseToTray) { HideToTray(); return; }
        _ = ExitAsync();
    }

    private async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        _poll?.Stop();
        try
        {
            if (_autotune.IsRunning)
            {
                BottomMessage.Text = "Завершаю подбор и возвращаю прежнюю стратегию…";
                _autotune.RequestCancel();
                await _autotune.WaitForIdleAsync(15000);
            }
            _host.Log.Info("ПРИЛОЖЕНИЕ", "Zapret Control Panel закрыт пользователем. Служба обхода продолжает работать.");
        }
        catch { }
        DisposeTray();
        _explicitExit = true;
        try { Close(); } catch { }
        Application.Current.Shutdown(0);
    }

    private void OnAutotuneFinished(AutotuneReport report)
    {
        UpdateShell();
        _ = _overview.OnShownAsync();
        try
        {
            if (_tray is not null && report.Success && report.Winner is not null)
                Notify(4000, "Автоподбор завершён", $"Активна стратегия: {report.Winner.DisplayName} ({report.Winner.EngineName} {report.Winner.EngineVersion}).", Forms.ToolTipIcon.Info);
        }
        catch { }
        BottomMessage.Text = report.Success ? $"Автоподбор завершён · победитель {report.Winner?.DisplayName}" : report.Cancelled ? "Автоподбор отменён" : "Автоподбор не завершён — подробности в журнале";
        BottomDot.Fill = Res(report.Success ? "Brush.Ok" : report.Cancelled ? "Brush.Warn" : "Brush.Danger");
    }

    // ── Automated visual capture for regression checks ─────────────────────────────
    private async Task RunCaptureAllAsync()
    {
        if (_captureDir is null) return;
        Directory.CreateDirectory(_captureDir);
        try { TrayIconFactory.SavePreview(Path.Combine(_captureDir, "tray")); } catch (Exception ex) { _host.Log.Warn("ТРЕЙ", "Не удалось сохранить превью значков: " + ex.Message); }
        string[] order = { "overview", "strategies", "lists", "autotune", "telegram", "dns", "journal", "updates", "diagnostics", "settings", "about" };
        for (int i = 0; i < order.Length; i++)
        {
            string key = order[i];
            Navigate(key, activate: false);
            try
            {
                Task wait = _pages[key] switch
                {
                    OverviewView ov => ov.OnShownAsync(),
                    DnsView dv => dv.OnShownAsync(),
                    StrategiesView sv => sv.OnShownAsync(),
                    ListsView lv => lv.OnShownAsync(),
                    AutotuneView av => av.OnShownAsync(),
                    TelegramProxyView tgv => tgv.OnShownAsync(),
                    UpdatesView uv => uv.OnShownAsync(),
                    DiagnosticsView dgv => dgv.OnShownAsync(),
                    SettingsView setv => setv.OnShownAsync(),
                    AboutView abv => abv.OnShownAsync(),
                    _ => Task.CompletedTask,
                };
                await wait;
            }
            catch { }
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(key == "overview" ? 700 : 450);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            CaptureVisual(Path.Combine(_captureDir, $"{i + 1}-{key}.png"));
        }
        _explicitExit = true;
        DisposeTray();
        Close();
        Application.Current.Shutdown(0);
    }

    private void CaptureVisual(string path)
    {
        RootGrid.UpdateLayout();
        int w = Math.Max(1, (int)Math.Round(RootGrid.ActualWidth));
        int h = Math.Max(1, (int)Math.Round(RootGrid.ActualHeight));
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(RootGrid);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        enc.Save(fs);
    }
}
