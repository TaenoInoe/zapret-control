using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ZapretControl.Services;

namespace ZapretControl.Views;

public partial class SettingsView : UserControl
{
    private readonly AppHost _host;
    private bool _ready;
    private bool _suppress;
    private bool _serviceBusy;
    private bool _updatesBusy;
    private bool _backupBusy;
    private UpdateInfo? _lastUpdateInfo;
    private readonly ObservableCollection<AccentOption> _accentOptions = new();

    public SettingsView(AppHost host)
    {
        InitializeComponent();
        _host = host;
        var s = host.Bypass.Settings;
        _suppress = true;
        StartWindowsToggle.IsChecked = StartupRegistration.IsEnabled() || s.StartWithWindows;
        MinimizedToggle.IsChecked = s.StartMinimized;
        CloseTrayToggle.IsChecked = s.CloseToTray;
        MinimizeTrayToggle.IsChecked = s.MinimizeToTray;
        ServiceAutoToggle.IsChecked = s.ServiceAutoStart;
        WatchdogToggle.IsChecked = s.WatchdogEnabled;
        _suppress = false;
        _ready = true;
        DataPathText.Text = host.Paths.ControlDir;
        foreach (var p in AccentTheme.Presets)
            _accentOptions.Add(new AccentOption { Hex = p.BaseHex, Title = p.Title, SwatchBrush = new SolidColorBrush(p.Base), CheckBrush = new SolidColorBrush(p.Ink) });
        AccentSwatches.ItemsSource = _accentOptions;
        RefreshEngineItems();
        SyncAccentUi();
        AccentTheme.Changed += () => { if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(SyncAccentUi)); };
        UpdateLiveStatus();
        UpdateWatchdogUi();
    }

    private void RefreshEngineItems()
    {
        if (EnginesList is null) return;
        EnginesList.ItemsSource = _host.Bypass.Engines.Select(e => new EngineViewItem
        {
            Title = $"{e.Name} {e.Version}", Badge = e.IsAvailable ? "ГОТОВО" : "НЕТ ФАЙЛОВ",
            Detail = $"{e.Tagline} · {e.StrategyCount} стратегий",
            TileBrush = (Brush)Application.Current.FindResource(e.Kind == EngineKind.Modern ? "Brush.AccentSoft" : "Brush.InfoSoft"),
            IconBrush = (Brush)Application.Current.FindResource(e.Kind == EngineKind.Modern ? "Brush.Accent" : "Brush.Info"),
        }).ToList();
    }

    private void SyncAccentUi()
    {
        var cur = AccentTheme.Current;
        foreach (var o in _accentOptions)
        {
            o.IsSelected = o.Hex.Equals(cur.BaseHex, StringComparison.OrdinalIgnoreCase);
            o.RingBrush = o.IsSelected ? Res("Brush.Text") : Brushes.Transparent;
        }
        AccentCurrentText.Text = $"Сейчас: {cur.Title} · {cur.BaseHex}";
        if (cur.IsPreset && !string.IsNullOrEmpty(CustomAccentBox.Text)) CustomAccentBox.Text = "";
        RefreshEngineItems();
    }

    private void SelectAccent(string hex)
    {
        var palette = AccentTheme.Apply(hex);
        _host.Bypass.Settings.AccentColor = palette.BaseHex;
        _host.Store.Save(_host.Bypass.Settings);
        _host.Log.Info("ОФОРМЛЕНИЕ", $"Цвет интерфейса: {palette.Title} ({palette.BaseHex}).");
        AccentFeedback.Text = palette.IsPreset ? $"Готово: акцент «{palette.Title}» применён во всех разделах." : $"Готово: свой цвет {palette.BaseHex} применён.";
        AccentFeedback.Foreground = Res("Brush.Ok");
        AccentFeedback.Visibility = Visibility.Visible;
        SyncAccentUi();
    }

    private void AccentSwatch_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string hex) SelectAccent(hex);
    }

    private void CustomAccentBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        CustomAccentPlaceholder.Visibility = string.IsNullOrEmpty(CustomAccentBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnCustomAccent_Click(object sender, RoutedEventArgs e) => ApplyCustomAccent();

    private void CustomAccentBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) { ApplyCustomAccent(); e.Handled = true; }
    }

    private void ApplyCustomAccent()
    {
        string raw = CustomAccentBox.Text.Trim();
        if (!AccentTheme.TryNormalizeHex(raw, out var hex))
        {
            AccentFeedback.Text = "Введите цвет в формате #RRGGBB, например #38BDF8.";
            AccentFeedback.Foreground = Res("Brush.Danger"); AccentFeedback.Visibility = Visibility.Visible;
            return;
        }
        if (!AccentTheme.IsReadableHex(hex))
        {
            AccentFeedback.Text = "Этот цвет слишком тёмный для акцента на тёмном фоне — выберите светлее.";
            AccentFeedback.Foreground = Res("Brush.Danger"); AccentFeedback.Visibility = Visibility.Visible;
            return;
        }
        SelectAccent(hex);
    }

    public void OnAccentChanged() => SyncAccentUi();

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    public Task OnShownAsync()
    {
        UpdateLiveStatus();
        return Task.CompletedTask;
    }

    public void UpdateLiveStatus()
    {
        var st = _host.Bypass.GetStatus();
        if (st.Running && st.ServiceRunning && st.IsManagedByUs && st.ServiceAuto)
        {
            ServiceLiveText.Text = "Служба zapret работает · автозапуск при загрузке включён";
            ServiceStateDot.Fill = Res("Brush.Ok");
        }
        else if (st.Running && st.ServiceRunning && !st.ServiceAuto)
        {
            ServiceLiveText.Text = "Служба zapret работает · автозапуск при загрузке выключен";
            ServiceStateDot.Fill = Res("Brush.Warn");
        }
        else if (st.Running)
        {
            ServiceLiveText.Text = "Движок запущен отдельным процессом · служба не активна";
            ServiceStateDot.Fill = Res("Brush.Warn");
        }
        else
        {
            ServiceLiveText.Text = st.ServiceInstalled ? "Служба zapret установлена, но сейчас остановлена" : "Служба zapret ещё не установлена";
            ServiceStateDot.Fill = Res("Brush.Muted");
        }
        if (!_serviceBusy && !_suppress)
        {
            _suppress = true;
            ServiceAutoToggle.IsChecked = _host.Bypass.Settings.ServiceAutoStart;
            _suppress = false;
        }
        BtnRestartService.IsEnabled = !_serviceBusy;
        if (BtnBackupExport is not null && BtnBackupRestore is not null) UpdateBackupButtons();
        UpdateWatchdogUi();
    }

    public void UpdateWatchdogUi()
    {
        var s = _host.Bypass.Settings;
        if (WatchdogToggle.IsChecked != s.WatchdogEnabled)
        {
            _suppress = true;
            try { WatchdogToggle.IsChecked = s.WatchdogEnabled; } finally { _suppress = false; }
        }
        if (!s.WatchdogEnabled)
        {
            WatchdogStatusText.Text = "Выключен · автоматические проверки не выполняются.";
            return;
        }
        string when = s.LastWatchdogCheckUtc is DateTime t ? t.ToLocalTime().ToString("HH:mm") : "ещё не было";
        string result = string.IsNullOrWhiteSpace(s.LastWatchdogResult) ? "Ожидание первой проверки" : s.LastWatchdogResult;
        WatchdogStatusText.Text = $"Включён · проверка каждые {s.WatchdogIntervalMinutes} мин · последняя: {when} · {result}";
    }

    private void WatchdogToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _suppress) return;
        bool enabled = WatchdogToggle.IsChecked == true;
        var s = _host.Bypass.Settings;
        s.WatchdogEnabled = enabled;
        s.LastWatchdogCheckUtc = null;
        s.LastWatchdogResult = enabled ? "Ожидание первой проверки" : "Выключен";
        _host.Bypass.SaveSettings();
        _host.Log.Info("СТОРОЖ", enabled ? "Сторож доступности включён пользователем (проверки только пока приложение открыто)." : "Сторож доступности выключен пользователем.");
        WatchdogFeedback.Text = enabled
            ? "Готово: сторож включён. Первая проверка — примерно через минуту, затем каждые 5 минут. Отключить можно этим же переключателем."
            : "Готово: сторож выключен. Автоматических проверок и возврата стратегии нет, обход работает как обычно.";
        WatchdogFeedback.Foreground = Res(enabled ? "Brush.Ok" : "Brush.Muted");
        WatchdogFeedback.Visibility = Visibility.Visible;
        UpdateWatchdogUi();
    }

    private void UpdateBackupButtons()
    {
        BtnBackupExport.IsEnabled = !_backupBusy && !_serviceBusy;
        BtnBackupRestore.IsEnabled = !_backupBusy && !_serviceBusy;
    }

    private void BtnBackupExport_Click(object sender, RoutedEventArgs e)
    {
        if (_backupBusy) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Сохранить резервную копию Zapret Control Panel", Filter = "Архив резервной копии (*.zip)|*.zip", DefaultExt = ".zip", AddExtension = true, OverwritePrompt = true,
            FileName = $"ZapretControl-backup-{DateTime.Now:yyyyMMdd-HHmm}.zip", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog() != true) return;
        _backupBusy = true; UpdateBackupButtons();
        BackupFeedback.Text = "Собираю настройки, списки и личные стратегии…"; BackupFeedback.Foreground = Res("Brush.Muted"); BackupFeedback.Visibility = Visibility.Visible;
        try
        {
            var r = _host.Backups.Export(dialog.FileName);
            BackupFeedback.Text = r.Ok ? $"{r.Message} Токены и секреты в архив не вошли." : r.Message;
            BackupFeedback.Foreground = Res(r.Ok ? "Brush.Ok" : "Brush.Danger");
        }
        catch (Exception ex) { BackupFeedback.Text = "Ошибка экспорта: " + ex.Message; BackupFeedback.Foreground = Res("Brush.Danger"); }
        finally { _backupBusy = false; UpdateBackupButtons(); }
    }

    private async void BtnBackupRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_backupBusy) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Выберите резервную копию Zapret Control Panel", Filter = "Архив резервной копии (*.zip)|*.zip", CheckFileExists = true, Multiselect = false };
        if (dialog.ShowDialog() != true) return;
        var answer = UiTranslator.MsgBox(Window.GetWindow(this),
            "Восстановить настройки, списки, личные стратегии и переключатели из выбранного архива?\n\nТекущие файлы будут заменены. Перед заменой автоматически создаётся резервная копия текущего состояния. Токены GitHub и секрет Telegram-прокси не затрагиваются. Если обход запущен, служба перезапустится для применения списков.",
            "Восстановление из резервной копии", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        _backupBusy = true; UpdateBackupButtons();
        BackupFeedback.Text = "Проверяю архив и сохраняю текущее состояние…"; BackupFeedback.Foreground = Res("Brush.Muted"); BackupFeedback.Visibility = Visibility.Visible;
        try
        {
            var r = _host.Backups.Restore(dialog.FileName);
            if (!r.Ok) { BackupFeedback.Text = r.Message; BackupFeedback.Foreground = Res("Brush.Danger"); return; }
            bool restartNeeded = _host.Bypass.GetStatus().Running;
            if (r.RestoredSettings is not null)
            {
                var live = _host.Bypass.Settings;
                BackupService.ApplySettings(live, r.RestoredSettings);
                _host.Store.Save(live);
                try
                {
                    var reg = StartupRegistration.SetEnabled(live.StartWithWindows, _host.Paths.ExePath);
                    if (!reg.Ok) _host.Log.Warn("ВОССТАНОВЛЕНИЕ", reg.Message);
                }
                catch (Exception ex) { _host.Log.Warn("ВОССТАНОВЛЕНИЕ", "Не удалось применить автозапуск оболочки: " + ex.Message); }
                AccentTheme.Apply(live.AccentColor);
                SyncAccentUi();
                _suppress = true;
                StartWindowsToggle.IsChecked = live.StartWithWindows; MinimizedToggle.IsChecked = live.StartMinimized;
                CloseTrayToggle.IsChecked = live.CloseToTray; MinimizeTrayToggle.IsChecked = live.MinimizeToTray;
                ServiceAutoToggle.IsChecked = live.ServiceAutoStart; WatchdogToggle.IsChecked = live.WatchdogEnabled;
                _suppress = false;
                if (!restartNeeded)
                {
                    var svc = _host.Bypass.GetStatus();
                    if (svc.ServiceInstalled) { try { _host.Bypass.Service.SetStartType(live.ServiceAutoStart); } catch { } }
                }
                _host.Bypass.SaveSettings();
                _host.Log.Info("ВОССТАНОВЛЕНИЕ", "Настройки из резервной копии применены. Токены и Telegram-прокси не изменялись.");
            }
            UpdateWatchdogUi();
            string result = r.Message + (r.RestoredSettings is not null ? " Настройки применены." : " В архиве не было settings.json — восстановлены только файлы.");
            if (restartNeeded)
            {
                BackupFeedback.Text = result + " Перезапускаю службу для применения списков…"; BackupFeedback.Foreground = Res("Brush.Muted");
                var restarted = await _host.Bypass.RestartAsync();
                result += restarted.Ok ? " Служба перезапущена на стратегии из резервной копии." : " Настройки сохранены, но служба не перезапустилась: " + restarted.Message;
                BackupFeedback.Foreground = Res(restarted.Ok ? "Brush.Ok" : "Brush.Warn");
            }
            else BackupFeedback.Foreground = Res("Brush.Ok");
            BackupFeedback.Text = result;
            UpdateLiveStatus();
        }
        catch (Exception ex)
        {
            _host.Log.Error("РЕЗЕРВНОЕ КОПИРОВАНИЕ", "Ошибка применения восстановления: " + ex.Message);
            BackupFeedback.Text = "Ошибка восстановления: " + ex.Message; BackupFeedback.Foreground = Res("Brush.Danger");
        }
        finally { _backupBusy = false; UpdateBackupButtons(); }
    }

    private void StartWindows_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _suppress) return;
        bool enabled = StartWindowsToggle.IsChecked == true;
        var r = StartupRegistration.SetEnabled(enabled, _host.Paths.ExePath);
        if (!r.Ok)
        {
            _suppress = true; StartWindowsToggle.IsChecked = !enabled; _suppress = false;
            WindowFeedback.Text = r.Message; WindowFeedback.Foreground = Res("Brush.Danger"); WindowFeedback.Visibility = Visibility.Visible;
            return;
        }
        _host.Bypass.Settings.StartWithWindows = enabled;
        _host.Store.Save(_host.Bypass.Settings);
        _host.Log.Info("НАСТРОЙКИ", enabled ? "Автозапуск оболочки при входе включён." : "Автозапуск оболочки при входе выключен.");
        WindowFeedback.Text = enabled ? "Оболочка будет тихо запускаться при входе в Windows." : "Автозапуск оболочки отключён. Служба обхода настраивается отдельно.";
        WindowFeedback.Foreground = Res("Brush.Ok"); WindowFeedback.Visibility = Visibility.Visible;
    }

    private void WindowOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _suppress) return;
        var s = _host.Bypass.Settings;
        s.StartMinimized = MinimizedToggle.IsChecked == true;
        s.CloseToTray = CloseTrayToggle.IsChecked == true;
        s.MinimizeToTray = MinimizeTrayToggle.IsChecked == true;
        _host.Store.Save(s);
    }

    private async void ServiceAuto_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _suppress || _serviceBusy) return;
        bool enabled = ServiceAutoToggle.IsChecked == true;
        _serviceBusy = true; ServiceAutoToggle.IsEnabled = false;
        ServiceFeedback.Text = enabled ? "Настраиваю автоматический запуск службы…" : "Переключаю службу в ручной запуск…";
        ServiceFeedback.Foreground = Res("Brush.Muted"); ServiceFeedback.Visibility = Visibility.Visible;
        try
        {
            var r = await _host.Bypass.SetAutoStartAsync(enabled);
            _serviceBusy = false; ServiceAutoToggle.IsEnabled = true;
            _suppress = true; ServiceAutoToggle.IsChecked = _host.Bypass.Settings.ServiceAutoStart; _suppress = false;
            ServiceFeedback.Text = r.Ok ? (enabled ? "Готово: обход автоматически стартует при загрузке Windows." : "Готово: обход больше не стартует автоматически при загрузке.") : r.Message;
            ServiceFeedback.Foreground = Res(r.Ok ? "Brush.Ok" : "Brush.Danger");
            UpdateLiveStatus();
        }
        catch (Exception ex)
        {
            _serviceBusy = false; ServiceAutoToggle.IsEnabled = true;
            ServiceFeedback.Text = "Ошибка: " + ex.Message; ServiceFeedback.Foreground = Res("Brush.Danger");
            _host.Log.Error("СЛУЖБА", ServiceFeedback.Text);
        }
    }

    private async void BtnRestartService_Click(object sender, RoutedEventArgs e)
    {
        if (_serviceBusy) return;
        _serviceBusy = true; UpdateLiveStatus();
        ServiceFeedback.Text = "Перезапускаю службу…"; ServiceFeedback.Foreground = Res("Brush.Muted"); ServiceFeedback.Visibility = Visibility.Visible;
        try
        {
            var r = await _host.Bypass.RestartAsync();
            _serviceBusy = false;
            ServiceFeedback.Text = r.Ok ? "Готово: служба перезапущена на выбранной стратегии." : r.Message;
            ServiceFeedback.Foreground = Res(r.Ok ? "Brush.Ok" : "Brush.Danger");
            UpdateLiveStatus();
        }
        catch (Exception ex) { _serviceBusy = false; ServiceFeedback.Text = "Ошибка: " + ex.Message; ServiceFeedback.Foreground = Res("Brush.Danger"); UpdateLiveStatus(); }
    }

    private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_updatesBusy) return;
        _updatesBusy = true; BtnCheckUpdates.IsEnabled = false; BtnCheckUpdatesText.Text = "Проверяю GitHub…";
        UpdateResultText.Foreground = Res("Brush.Muted"); UpdateResultText.Text = "Запрашиваю последний стабильный релиз Flowseal…";
        try
        {
            var installed = _host.Bypass.Engines.FirstOrDefault(e => e.Kind == EngineKind.Modern)?.Version ?? "2.0.0";
            var info = await _host.Updates.CheckLatestEngineAsync(installed);
            _lastUpdateInfo = info;
            UpdateResultText.Text = info.Message;
            UpdateResultText.Foreground = Res(info.Ok ? (info.IsNewer ? "Brush.Warn" : "Brush.Ok") : "Brush.Danger");
            if (info.Ok)
            {
                BtnReleaseText.Text = info.IsNewer ? $"Что нового в {info.LatestTag}" : "Страница релизов";
                _host.Log.Info("ОБНОВЛЕНИЯ", info.Message);
            }
        }
        catch (Exception ex) { UpdateResultText.Text = "Ошибка проверки: " + ex.Message; UpdateResultText.Foreground = Res("Brush.Danger"); }
        finally { _updatesBusy = false; BtnCheckUpdates.IsEnabled = true; BtnCheckUpdatesText.Text = "Проверить обновления"; }
    }

    private void BtnRelease_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var url = _lastUpdateInfo?.Url is { Length: > 0 } u && _lastUpdateInfo.Ok ? u : UpdateService.ReleasesPage;
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex) { _host.Log.Warn("ОБНОВЛЕНИЯ", "Не удалось открыть ссылку: " + ex.Message); }
    }

    private void BtnOpenData_Click(object sender, RoutedEventArgs e) => OpenFolder(_host.Paths.ControlDir);
    private void BtnOpenLogs_Click(object sender, RoutedEventArgs e) => OpenFolder(_host.Paths.LogsDir);

    private void OpenFolder(string path)
    {
        try { Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
        catch (Exception ex) { _host.Log.Warn("НАСТРОЙКИ", "Не удалось открыть папку: " + ex.Message); }
    }
}

public sealed class EngineViewItem
{
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Badge { get; set; } = "";
    public Brush TileBrush { get; set; } = Brushes.Transparent;
    public Brush IconBrush { get; set; } = Brushes.White;
}

public sealed class AccentOption : ObservableObject
{
    private bool _isSelected;
    private Brush _ringBrush = Brushes.Transparent;
    public string Hex { get; set; } = "";
    public string Title { get; set; } = "";
    public Brush SwatchBrush { get; set; } = Brushes.Transparent;
    public Brush CheckBrush { get; set; } = Brushes.Black;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public Brush RingBrush { get => _ringBrush; set => Set(ref _ringBrush, value); }
}
