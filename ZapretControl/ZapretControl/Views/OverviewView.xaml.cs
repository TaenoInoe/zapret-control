using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using ZapretControl.Core.Models;
using ZapretControl.Core.Services;
using ZapretControl.Services;

namespace ZapretControl.Views;

public partial class OverviewView : UserControl
{
    private readonly AppHost _host;
    private readonly ObservableCollection<TargetTestResult> _diagRows = new();
    private bool _busy;
    private bool _diagBusy;
    private bool _dnsBusy;
    private bool _modeBusy;
    private bool _orbAnimating;
    private BypassStatus _status = new();
    private DnsStatus _dns = new();

    public event Action? AutotuneRequested;
    public event Action? DnsRequested;
    public event Action? JournalRequested;

    public OverviewView(AppHost host)
    {
        InitializeComponent();
        _host = host;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(ModeFeedback, System.Windows.Automation.AutomationLiveSetting.Polite);
        DiagItems.ItemsSource = _diagRows;
        AccentTheme.Changed += () => { if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(() => ApplyStatus(_host.Bypass.GetStatus()))); };
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    private static Geometry Geo(string key) => (Geometry)Application.Current.FindResource(key);

    public async Task OnShownAsync()
    {
        ApplyStatus(_host.Bypass.GetStatus());
        RefreshQuickModes();
        var dnsTask = RefreshDnsAsync();
        if (_diagRows.Count == 0 && !_diagBusy) await RunDiagnosticsAsync();
        await dnsTask;
    }

    /// <summary>After an automatic or tray-initiated resume the old availability rows belong to the paused state; probe again.</summary>
    public Task RefreshAfterResumeAsync() => RunDiagnosticsAsync();

    public void ApplyStatus(BypassStatus s)
    {
        _status = s;
        var settings = _host.Bypass.Settings;
        bool on = s.Running;
        bool paused = !on && s.Pause.IsActive;
        HeroCard.Background = Res(on ? "Brush.HeroActive" : "Brush.HeroIdle");
        HeroCard.BorderBrush = Res(on ? "Brush.AccentBorder" : paused ? "Brush.WarnSoft" : "Brush.Border");
        HeroTitle.Text = on ? "Обход работает" : paused ? "Обход на паузе" : "Обход остановлен";
        HeroEyebrowDot.Fill = Res(on ? "Brush.Accent" : paused ? "Brush.Warn" : "Brush.Muted");
        HeroEyebrow.Foreground = Res(on ? "Brush.Accent" : paused ? "Brush.Warn" : "Brush.Muted");
        HeroEyebrow.Text = on ? "СОЕДИНЕНИЕ ЗАЩИЩЕНО" : paused ? (s.Pause.Mode == BypassPauseMode.UntilReboot ? "ПАУЗА ДО ПЕРЕЗАГРУЗКИ WINDOWS" : $"ПАУЗА ДО {s.Pause.ResumeAtLocalLabel}") : "СИСТЕМНЫЙ ОБХОД ВЫКЛЮЧЕН";

        var (strategy, engine) = _host.Bypass.ResolveActive();
        string stratName = strategy?.FileName ?? settings.ActiveStrategy;
        string engName = engine is null ? "ядро не найдено" : $"{engine.Name} {engine.Version}";
        HeroStrategy.Text = on ? $"{stratName}   ·   {engName}" : $"Выбрано: {stratName}   ·   {engName}";
        if (on && !s.ServiceRunning)
        {
            HeroDescription.Text = "Движок работает отдельным процессом. Нажмите «Остановить», затем «Запустить», чтобы закрепить обход автоматической службой Windows.";
            HeroEyebrow.Text = "ПРОЦЕСС ВНЕ СЛУЖБЫ";
            HeroEyebrowDot.Fill = Res("Brush.Warn");
            HeroEyebrow.Foreground = Res("Brush.Warn");
        }
        else if (paused) HeroDescription.Text = s.Pause.Mode == BypassPauseMode.UntilReboot
            ? "Обход не будет запускаться до перезагрузки Windows. Автозапуск службы сохранён: после перезагрузки обход включится снова."
            : s.Pause.WindowsTaskScheduled
                ? $"Обход приостановлен по таймеру и включится автоматически в {s.Pause.ResumeAtLocalLabel}. Задание планировщика Windows сработает, даже если полностью закрыть приложение."
                : $"Обход приостановлен по таймеру и включится автоматически в {s.Pause.ResumeAtLocalLabel}. Задание Windows не зарегистрировано — приложение должно оставаться открытым или в трее.";
        else HeroDescription.Text = on
            ? "Служба Windows удерживает соединение и стартует вместе с системой. Открывать приложение для этого не нужно."
            : "Включите обход — приложение установит службу Windows с автозапуском и сразу проверит доступность сервисов.";

        // Orb and main button
        var accent = Res("Brush.Accent");
        var muted = Res("Brush.Muted");
        OrbGlyph.Stroke = on ? accent : paused ? Res("Brush.Warn") : Res("Brush.TextSoft");
        OrbActionText.Foreground = on ? accent : paused ? Res("Brush.Warn") : muted;
        OrbActionText.Text = on ? "ОТКЛЮЧИТЬ" : paused ? "ПРОДОЛЖИТЬ" : "ВКЛЮЧИТЬ";
        OrbCore.Stroke = on ? Res("Brush.AccentBorder") : Res("Brush.Border");
        OrbRing.Stroke = on ? Res("Brush.AccentBorder") : Res("Brush.Border");
        var pal = AccentTheme.Current;
        OrbHalo.Stroke = on ? new SolidColorBrush(Color.FromArgb(42, pal.Base.R, pal.Base.G, pal.Base.B)) : new SolidColorBrush(Color.FromArgb(20, 49, 68, 85));
        var glow = new RadialGradientBrush();
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(102, pal.Base.R, pal.Base.G, pal.Base.B), 0.32));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(36, pal.Base.R, pal.Base.G, pal.Base.B), 0.62));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, pal.Base.R, pal.Base.G, pal.Base.B), 1.0));
        OrbGlow.Fill = glow;
        OrbCore.Fill = new LinearGradientBrush(pal.Soft, Color.FromRgb(16, 25, 33), new Point(0, 0), new Point(1, 1));

        if (on && !_orbAnimating)
        {
            _orbAnimating = true;
            OrbitRotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(24)) { RepeatBehavior = RepeatBehavior.Forever });
            OrbGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1.0, TimeSpan.FromSeconds(2.6)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        }
        else if (!on && _orbAnimating)
        {
            _orbAnimating = false;
            OrbitRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            OrbitRotate.Angle = 0;
            OrbGlow.BeginAnimation(OpacityProperty, null);
            OrbGlow.Opacity = 0;
        }

        BtnToggle.Style = (Style)FindResource(on ? "Button.DangerOutlined" : "Button.Primary");
        BtnToggleText.Text = on ? "Остановить обход" : paused ? "Продолжить обход" : "Запустить обход";
        BtnToggleIcon.Data = Geo(on ? "Icon.Stop" : "Icon.Play");

        // Metric 1: service / autostart
        if (s.Running && s.ServiceRunning && s.ServiceAuto && s.IsManagedByUs)
        {
            AutoValueText.Text = "Включён";
            AutoSubText.Text = "Служба стартует при загрузке Windows — до входа в систему.";
            AutoDot.Fill = Res("Brush.Ok");
        }
        else if (s.Running && s.ServiceRunning && !s.ServiceAuto)
        {
            AutoValueText.Text = "Выключен";
            AutoSubText.Text = "Служба запущена вручную. Включите автозапуск в настройках.";
            AutoDot.Fill = Res("Brush.Warn");
        }
        else if (s.Running)
        {
            AutoValueText.Text = "Вне службы";
            AutoSubText.Text = "Процесс не переживёт перезагрузку. Перезапустите обход.";
            AutoDot.Fill = Res("Brush.Warn");
        }
        else if (paused)
        {
            AutoValueText.Text = "На паузе";
            AutoSubText.Text = s.Pause.Mode == BypassPauseMode.UntilReboot ? "До перезагрузки Windows · автозапуск службы сохранён." : s.Pause.WindowsTaskScheduled ? $"До {s.Pause.ResumeAtLocalLabel} · задание Windows зарегистрировано." : $"До {s.Pause.ResumeAtLocalLabel} · автовозобновление при открытом приложении.";
            AutoDot.Fill = Res("Brush.Warn");
        }
        else
        {
            AutoValueText.Text = settings.ServiceAutoStart ? "Настроен · обход выключен" : "Выключен";
            AutoSubText.Text = settings.ServiceAutoStart ? "Служба установлена, но сейчас остановлена вручную." : "После перезагрузки обход не запустится автоматически.";
            AutoDot.Fill = Res("Brush.Muted");
        }

        // Metric 2 from cached DNS; subtitle updates asynchronously.
        ApplyDnsStatus();

        // Metric 3: engine
        if (engine is not null)
        {
            int count = _host.Bypass.ScanStrategies().Count(x => x.EngineId == engine.Id);
            CoreValueText.Text = $"{engine.Name} {engine.Version}";
            CoreSubText.Text = $"{count} стратегий · {(strategy?.IsCustom == true ? "личная" : "выбранная")} активна";
        }
        else { CoreValueText.Text = "Ядро не найдено"; CoreSubText.Text = "Переустановите приложение."; }
        UpdateButtons();
    }

    private void ApplyDnsStatus()
    {
        var preset = DnsService.FindPreset(_host.Bypass.Settings.DnsPreset);
        if (_dns.Adapters.Count == 0 && string.IsNullOrEmpty(_dns.DohMode))
        {
            DnsValueText.Text = "Нет данных";
            DnsSubText.Text = "Не удалось прочитать настройки активного адаптера.";
            DnsDot.Fill = Res("Brush.Muted");
            return;
        }
        var primary = _dns.Adapters.FirstOrDefault();
        string servers = primary is null ? "нет активного адаптера" : string.Join(" · ", primary.Servers);
        if (_dns.IsManagedOnPc && _dns.MatchesPreset)
        {
            DnsValueText.Text = "DoH на ПК включён";
            DnsSubText.Text = $"{servers} · {preset?.Title ?? "защищённый профиль"}";
            DnsDot.Fill = Res("Brush.Ok");
        }
        else if (primary is not null)
        {
            DnsValueText.Text = primary.IsStatic ? "DNS настроен вручную" : "DNS от роутера";
            DnsSubText.Text = $"{servers} · {(primary.IsStatic ? "static" : "DHCP")} · нажмите, чтобы включить на ПК";
            DnsDot.Fill = Res(primary.IsStatic ? "Brush.Info" : "Brush.Muted");
        }
    }

    public async Task RefreshDnsAsync()
    {
        if (_dnsBusy) return;
        _dnsBusy = true;
        try
        {
            _dns = await _host.Dns.QueryStatusAsync(_host.Bypass.Settings.DnsPreset);
            ApplyDnsStatus();
        }
        finally { _dnsBusy = false; }
    }

    private void UpdateButtons()
    {
        BtnToggle.IsEnabled = !_busy;
        HeroPower.IsEnabled = !_busy;
        BtnDiagnose.IsEnabled = !_busy && !_diagBusy;
        BtnDiagnoseText.Text = _diagBusy ? "Проверяю…" : "Проверить доступ";
    }

    private void Feedback(string text, string brushKey)
    {
        HeroFeedback.Text = text;
        HeroFeedback.Foreground = Res(brushKey);
        HeroFeedback.Visibility = Visibility.Visible;
    }

    private async void BtnToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        HeroFeedback.Visibility = Visibility.Collapsed;
        try
        {
            BypassStatus st = _host.Bypass.GetStatus();
            OperationResult result;
            if (st.Running) result = await _host.Bypass.StopAsync();
            else
            {
                var (strategy, _) = _host.Bypass.ResolveActive();
                if (strategy is null) { Feedback("Активная стратегия не найдена. Выберите её в разделе «Стратегии».", "Brush.Danger"); return; }
                result = await _host.Bypass.StartAsync(strategy, persist: true, autoStart: _host.Bypass.Settings.ServiceAutoStart);
            }
            var now = _host.Bypass.GetStatus();
            ApplyStatus(now);
            if (!result.Ok) Feedback(result.Message, "Brush.Danger");
            else Feedback(now.Running ? "Готово. Служба запущена, доступность проверяется…" : "Обход остановлен. Служба останется остановленной до следующего запуска.", "Brush.Ok");
            if (now.Running) await RunDiagnosticsAsync();
            _ = RefreshDnsAsync();
        }
        catch (Exception ex)
        {
            _host.Log.Error("ОБХОД", "Ошибка переключения: " + ex.Message);
            Feedback("Ошибка: " + ex.Message, "Brush.Danger");
        }
        finally
        {
            _busy = false;
            ApplyStatus(_host.Bypass.GetStatus());
        }
    }

    private async void BtnDiagnose_Click(object sender, RoutedEventArgs e) => await RunDiagnosticsAsync();

    public async Task RunDiagnosticsAsync()
    {
        if (_diagBusy) return;
        var targets = _host.Bypass.Settings.Targets.Where(t => t.IsEnabled).ToList();
        _diagRows.Clear();
        foreach (var t in targets)
            _diagRows.Add(new TargetTestResult { Title = t.Title, Url = t.Host, Group = t.Group, IsPending = true, Status = "Проверяю…" });
        if (_diagRows.Count == 0)
        {
            DiagSummaryText.Text = "Нет активных целей для проверки";
            return;
        }
        _diagBusy = true;
        DiagSummaryText.Text = "Проверяю доступность сервисов…";
        DiagTimeText.Text = "";
        UpdateButtons();
        try
        {
            var report = await _host.Diagnostics.RunAsync(targets, 5000);
            foreach (var row in _diagRows)
            {
                var o = report.Outcomes.FirstOrDefault(x => x.Url == row.Url) ?? report.Outcomes.FirstOrDefault(x => x.Title == row.Title);
                if (o is null) continue;
                row.IsPending = false;
                row.Status = o.Ok ? (o.HttpStatus is >= 400 ? $"Доступен · HTTP {o.HttpStatus}" : "Доступен") : (o.Stage == "DNS" ? "DNS не отвечает" : o.Stage == "TLS" ? "Ошибка TLS" : "Нет ответа");
                row.Latency = o.Ok ? $"{o.LatencyMs} мс" : "—";
                row.Detail = o.Detail;
                row.Ok = o.Ok;
            }
            DiagSummaryText.Text = report.Score == report.MaxScore
                ? $"Все проверенные сервисы доступны · {report.Score} из {report.MaxScore}"
                : $"{report.Score} из {report.MaxScore} · {report.Verdict}";
            DiagTimeText.Text = $"Проверено в {DateTime.Now:HH:mm:ss}";
            _host.Bypass.Settings.LastDiagnosticsUtc = DateTime.UtcNow;
            _host.Store.Save(_host.Bypass.Settings);
        }
        catch (Exception ex)
        {
            DiagSummaryText.Text = "Проверка не выполнена: " + ex.Message;
        }
        finally
        {
            _diagBusy = false;
            UpdateButtons();
        }
    }

    private void DnsCard_Click(object sender, MouseButtonEventArgs e) => DnsRequested?.Invoke();
    private void GoDns_Click(object sender, RoutedEventArgs e) => DnsRequested?.Invoke();
    private void GoAutotune_Click(object sender, RoutedEventArgs e) => AutotuneRequested?.Invoke();
    private void GoJournal_Click(object sender, RoutedEventArgs e) => JournalRequested?.Invoke();

    private void RefreshQuickModes()
    {
        var settings = _host.Bypass.Settings;
        var installed = _host.Bypass.ScanStrategies();
        foreach (var (slot, label, button) in new[] { ("games", ModeGamesStrategy, BtnModeGamesApply), ("video", ModeVideoStrategy, BtnModeVideoApply), ("minimum", ModeMinimumStrategy, BtnModeMinimumApply) })
        {
            var stored = QuickModePolicy.Find(settings, slot);
            var found = QuickModePolicy.Resolve(settings, slot, installed);
            label.Text = stored is null ? Localizer.T("modes.unassigned") : found?.DisplayName ?? Localizer.T("modes.unavailable", stored.StrategyFileName);
            label.Foreground = Res(found is not null ? "Brush.Text" : "Brush.Muted");
            button.IsEnabled = found is not null && !_modeBusy && !_busy;
        }
    }

    private void ModeAssign_Click(object sender, RoutedEventArgs e)
    {
        if (_modeBusy || sender is not FrameworkElement { Tag: string slot }) return;
        var settings = _host.Bypass.Settings;
        var strategy = _host.Bypass.ScanStrategies().FirstOrDefault(s => s.IsActive && s.EngineId.Equals(settings.ActiveEngineId, StringComparison.OrdinalIgnoreCase) && s.FileName.Equals(settings.ActiveStrategy, StringComparison.OrdinalIgnoreCase))
            ?? _host.Bypass.ScanStrategies().FirstOrDefault(s => s.EngineId.Equals(settings.ActiveEngineId, StringComparison.OrdinalIgnoreCase) && s.FileName.Equals(settings.ActiveStrategy, StringComparison.OrdinalIgnoreCase));
        if (strategy is null) { Feedback(Localizer.T("modes.needActive"), "Brush.Warn"); return; }
        var engine = _host.Bypass.Engines.FirstOrDefault(x => x.Id.Equals(strategy.EngineId, StringComparison.OrdinalIgnoreCase));
        if (engine is null) { Feedback(Localizer.T("modes.noSource"), "Brush.Warn"); return; }
        var r = QuickModePolicy.Assign(settings, slot, engine, strategy);
        if (!r.Ok) { Feedback(r.Message, "Brush.Danger"); return; }
        _host.Store.Save(settings);
        _host.Log.Info("РЕЖИМЫ", Localizer.IsEnglish ? $"Quick mode “{Localizer.T("mode." + slot)}” assigned to {strategy.FileName} ({engine.Id})." : $"Быстрому режиму «{Localizer.T("mode." + slot)}» назначена стратегия {strategy.FileName} ({engine.Id}).");
        RefreshQuickModes();
        Feedback(Localizer.T("modes.assigned", Localizer.T("mode." + slot), strategy.DisplayName), "Brush.Ok");
    }

    private async void ModeApply_Click(object sender, RoutedEventArgs e)
    {
        if (_modeBusy || _busy || sender is not FrameworkElement { Tag: string slot }) return;
        var settings = _host.Bypass.Settings; var installed = _host.Bypass.ScanStrategies(); var strategy = QuickModePolicy.Resolve(settings, slot, installed);
        if (strategy is null) { RefreshQuickModes(); Feedback(Localizer.T("modes.unavailable", QuickModePolicy.Find(settings, slot)?.StrategyFileName ?? "—"), "Brush.Warn"); return; }
        _modeBusy = true; RefreshQuickModes(); ModeFeedback.Visibility = Visibility.Collapsed;
        try
        {
            var status = _host.Bypass.GetStatus();
            if (status.Running && settings.ActiveEngineId.Equals(strategy.EngineId, StringComparison.OrdinalIgnoreCase) && settings.ActiveStrategy.Equals(strategy.FileName, StringComparison.OrdinalIgnoreCase))
            { QuickModePolicy.MarkUsed(settings, slot); _host.Store.Save(settings); Feedback(Localizer.T("modes.running", Localizer.T("mode." + slot)), "Brush.Ok"); return; }
            var r = await _host.Bypass.StartAsync(strategy, true, settings.ServiceAutoStart);
            if (r.Ok) { QuickModePolicy.MarkUsed(settings, slot); _host.Store.Save(settings); _host.Log.Success("РЕЖИМЫ", Localizer.IsEnglish ? $"Quick mode “{Localizer.T("mode." + slot)}” started {strategy.FileName}." : $"Быстрый режим «{Localizer.T("mode." + slot)}» запустил {strategy.FileName}."); Feedback(Localizer.T("modes.started", Localizer.T("mode." + slot), strategy.DisplayName), "Brush.Ok"); }
            else Feedback(Localizer.T("modes.failed", r.Message), "Brush.Danger");
            ApplyStatus(_host.Bypass.GetStatus());
        }
        catch (Exception ex) { _host.Log.Error("РЕЖИМЫ", (Localizer.IsEnglish ? "Quick mode start failed: " : "Ошибка запуска быстрого режима: ") + ex.Message); Feedback(Localizer.T("modes.failed", ex.Message), "Brush.Danger"); }
        finally { _modeBusy = false; RefreshQuickModes(); }
    }

    private void ModeClear_Click(object sender, RoutedEventArgs e)
    {
        if (_modeBusy || sender is not FrameworkElement { Tag: string slot }) return;
        var settings = _host.Bypass.Settings;
        if (!QuickModePolicy.Clear(settings, slot)) { Feedback(Localizer.T("modes.nothingToClear"), "Brush.Muted"); return; }
        _host.Store.Save(settings); _host.Log.Info("РЕЖИМЫ", Localizer.IsEnglish ? $"Quick mode “{Localizer.T("mode." + slot)}” assignment removed." : $"Назначение быстрого режима «{Localizer.T("mode." + slot)}» удалено.");
        RefreshQuickModes(); Feedback(Localizer.T("modes.cleared", Localizer.T("mode." + slot)), "Brush.Ok");
    }
}
