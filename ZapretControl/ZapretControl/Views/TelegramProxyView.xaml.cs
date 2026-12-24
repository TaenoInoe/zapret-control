using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZapretControl.Services;

namespace ZapretControl.Views;

public partial class TelegramProxyView : UserControl
{
    private const string LocalConnectHint = "Кнопка «Открыть в Telegram» доступна после запуска прокси. Если Telegram не реагирует, скопируйте ссылку, отправьте её в «Избранное» и нажмите на сообщение со ссылкой.";
    private const string TailscaleConnectHint = "Ссылка содержит Tailscale-адрес ПК 100.x. На телефоне выберите прокси с этим адресом или отправьте ссылку в «Избранное». На самом ПК Telegram может продолжать работать через 127.0.0.1.";
    private readonly AppHost _host;
    private bool _ready;
    private bool _busy;
    private bool _sync;
    private bool _portInitialized;
    private string _defaultConnectHint = LocalConnectHint;
    private Window? _qrWindow;

    public TelegramProxyView(AppHost host)
    {
        InitializeComponent();
        _host = host;
        _ready = true;
        AccentTheme.Changed += () => { if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(() => RefreshStatus())); };
        RefreshStatus(forcePort: true);
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    public Task OnShownAsync()
    {
        RefreshStatus();
        return Task.CompletedTask;
    }

    public void RefreshStatus(bool forcePort = false)
    {
        if (!_ready) return;
        var st = _host.TgWsProxy.GetState();
        if (forcePort || !_portInitialized && !PortBox.IsKeyboardFocused)
        {
            if (!PortBox.IsKeyboardFocused || forcePort) PortBox.Text = st.Port.ToString();
            _portInitialized = true;
        }
        EndpointText.Text = st.TailscaleAccessEnabled && !st.TailscaleRunning ? "Tailscale не активен" : st.Endpoint;
        HostText.Text = st.TailscaleAccessEnabled && !st.TailscaleRunning ? "—" : st.Host;
        PortText.Text = st.Port.ToString();
        SecretMaskedText.Text = st.MaskedSecret;
        PidText.Text = st.Running ? string.Join(" · ", st.ProcessIds) : "—";
        _sync = true;
        AutoStartToggle.IsChecked = st.AutostartRegistered;
        TailscaleToggle.IsChecked = st.TailscaleAccessEnabled;
        TgProxyWatchdogToggle.IsChecked = _host.Bypass.Settings.TgProxyWatchdogEnabled;
        _sync = false;
        UpdateConnectHint(st);

        if (!st.Installed)
        {
            ProxyStatusTitle.Text = "Модуль не установлен";
            ProxyStatusSubtitle.Text = "Встроенный бинарник не распакован. Перезапустите Zapret Control Panel или проверьте журнал.";
            ProxyStatusDot.Fill = Res("Brush.Danger");
            StatusCard.Background = Res("Brush.HeroIdle");
        }
        else if (st.Running && st.Listening)
        {
            ProxyStatusTitle.Text = "Прокси работает";
            if (st.TailscaleAccessEnabled && st.TailscaleRunning)
            {
                ProxyStatusSubtitle.Text = $"Прокси работает локально (127.0.0.1:{st.Port}) и доступен устройствам Tailscale по {st.TailscaleIp}:{st.Port}. На телефоне выберите прокси с этим адресом.";
                ProxyStatusDot.Fill = Res("Brush.Ok");
            }
            else if (st.TailscaleAccessEnabled)
            {
                ProxyStatusSubtitle.Text = $"Прокси работает локально, но Tailscale на ПК сейчас не активен — адрес 100.x недоступен. Включите Tailscale для доступа с телефона.";
                ProxyStatusDot.Fill = Res("Brush.Warn");
            }
            else
            {
                ProxyStatusSubtitle.Text = $"Локальный MTProto-мост слушает {st.Endpoint}. Подключите Telegram по ссылке справа.";
                ProxyStatusDot.Fill = Res("Brush.Ok");
            }
            StatusCard.Background = Res("Brush.HeroActive");
        }
        else if (st.Running)
        {
            ProxyStatusTitle.Text = "Прокси запускается…";
            ProxyStatusSubtitle.Text = $"Процесс уже работает, ожидаю открытия локального порта {st.Port}.";
            ProxyStatusDot.Fill = Res("Brush.Warn");
            StatusCard.Background = Res("Brush.HeroActive");
        }
        else if (st.ExternalInstanceRunning)
        {
            ProxyStatusTitle.Text = "Обнаружен внешний tg-ws-proxy";
            ProxyStatusSubtitle.Text = "Уже запущена другая копия tg-ws-proxy. Закройте её через её значок в трее, чтобы управлять встроенным модулем отсюда.";
            ProxyStatusDot.Fill = Res("Brush.Warn");
            StatusCard.Background = Res("Brush.HeroIdle");
        }
        else if (st.PortBusyByOther)
        {
            ProxyStatusTitle.Text = "Прокси остановлен";
            ProxyStatusSubtitle.Text = $"Порт {st.Port} занят другим приложением. Укажите свободный порт в настройках модуля справа.";
            ProxyStatusDot.Fill = Res("Brush.Warn");
            StatusCard.Background = Res("Brush.HeroIdle");
        }
        else
        {
            ProxyStatusTitle.Text = "Прокси остановлен";
            ProxyStatusSubtitle.Text = st.TailscaleAccessEnabled
                ? (st.TailscaleRunning ? $"Будет доступен локально и в Tailscale по {st.TailscaleIp}:{st.Port}. Нажмите «Запустить прокси»." : "Доступ из Tailscale включён, но Tailscale на ПК сейчас не активен. Запустите Tailscale, затем прокси.")
                : "Локальный мост выключен. Запустите его, когда нужен Telegram: трафик других приложений не затрагивается.";
            ProxyStatusDot.Fill = Res("Brush.Muted");
            StatusCard.Background = Res("Brush.HeroIdle");
        }
        UpdateButtons(st);
    }

    private void UpdateConnectHint(TgWsProxyState st, bool force = false)
    {
        string wanted = st.TailscaleAccessEnabled ? TailscaleConnectHint : LocalConnectHint;
        if (force || string.IsNullOrEmpty(ConnectFeedback.Text) || ConnectFeedback.Text == _defaultConnectHint)
        {
            ConnectFeedback.Text = wanted;
            ConnectFeedback.Foreground = Res("Brush.Muted");
        }
        _defaultConnectHint = wanted;
    }

    private void UpdateButtons(TgWsProxyState? state = null)
    {
        var st = state ?? _host.TgWsProxy.GetState();
        BtnStart.Visibility = st.Running || st.ExternalInstanceRunning ? Visibility.Collapsed : Visibility.Visible;
        BtnStop.Visibility = st.Running ? Visibility.Visible : Visibility.Collapsed;
        BtnRestart.Visibility = st.Running ? Visibility.Visible : Visibility.Collapsed;
        bool idle = !_busy;
        BtnStart.IsEnabled = idle && st.Installed && st.ConfigOk;
        BtnStop.IsEnabled = idle;
        BtnRestart.IsEnabled = idle;
        PortBox.IsEnabled = idle;
        BtnSavePort.IsEnabled = idle;
        AutoStartToggle.IsEnabled = idle;
        TgProxyWatchdogToggle.IsEnabled = idle;
        TailscaleToggle.IsEnabled = idle;
        BtnOpenTelegram.IsEnabled = idle && st.Running && st.Listening;
        BtnCopyLink.IsEnabled = idle && st.Link.Length > 0;
        BtnQrCode.IsEnabled = idle && st.Link.Length > 0;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateButtons();
    }

    private static void ShowFeedback(TextBlock target, string text, string brushKey)
    {
        target.Text = text;
        target.Foreground = (Brush)Application.Current.FindResource(brushKey);
        target.Visibility = Visibility.Visible;
    }

    private async Task ExecuteAsync(Func<Task<OperationResult>> action, string busyMessage)
    {
        if (_busy) return;
        _busy = true;
        ShowFeedback(ProxyFeedback, busyMessage, "Brush.Muted");
        UpdateButtons();
        try
        {
            var r = await action();
            ShowFeedback(ProxyFeedback, r.Message, r.Ok ? "Brush.Ok" : "Brush.Danger");
        }
        catch (Exception ex)
        {
            _host.Log.Error("TELEGRAM", "Ошибка операции с прокси: " + ex.Message);
            ShowFeedback(ProxyFeedback, "Не удалось выполнить действие: " + ex.Message, "Brush.Danger");
        }
        finally
        {
            _busy = false;
            RefreshStatus();
        }
    }

    private async void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteAsync(() => _host.TgWsProxy.StartAsync(), "Запускаю встроенный tg-ws-proxy и проверяю локальный порт…");
        UpdateConnectHint(_host.TgWsProxy.GetState(), force: true);
    }

    private async void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteAsync(() => _host.TgWsProxy.StopAsync(), "Останавливаю Telegram-прокси…");
        UpdateConnectHint(_host.TgWsProxy.GetState(), force: true);
    }

    private async void BtnRestart_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteAsync(() => _host.TgWsProxy.RestartAsync(), "Перезапускаю Telegram-прокси с текущим портом…");
    }

    private async void BtnSavePort_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        string raw = PortBox.Text.Trim();
        if (!int.TryParse(raw, out int port) || port is < 1 or > 65535)
        {
            ShowFeedback(SettingsFeedback, "Порт должен быть целым числом от 1 до 65535, например 1443.", "Brush.Danger");
            return;
        }
        bool wasRunning = _host.TgWsProxy.GetState().Running;
        _busy = true;
        ShowFeedback(SettingsFeedback, wasRunning ? "Сохраняю порт и перезапускаю прокси…" : "Сохраняю порт…", "Brush.Muted");
        UpdateButtons();
        try
        {
            var saved = _host.TgWsProxy.SavePort(port);
            if (!saved.Ok) { ShowFeedback(SettingsFeedback, saved.Message, "Brush.Danger"); return; }
            if (wasRunning)
            {
                var restarted = await _host.TgWsProxy.RestartAsync();
                ShowFeedback(SettingsFeedback, restarted.Ok ? $"Порт {port} сохранён. Прокси перезапущен и слушает новый порт. Обновите подключение в Telegram." : $"Порт {port} сохранён, но перезапуск не удался: {restarted.Message}", restarted.Ok ? "Brush.Ok" : "Brush.Warn");
                UpdateConnectHint(_host.TgWsProxy.GetState(), force: true);
            }
            else ShowFeedback(SettingsFeedback, $"Порт {port} сохранён. Он будет использован при следующем запуске прокси.", "Brush.Ok");
        }
        catch (Exception ex)
        {
            _host.Log.Error("TELEGRAM", "Ошибка сохранения порта прокси: " + ex.Message);
            ShowFeedback(SettingsFeedback, "Не удалось сохранить порт: " + ex.Message, "Brush.Danger");
        }
        finally
        {
            _busy = false;
            _portInitialized = false;
            RefreshStatus(forcePort: true);
        }
    }

    private async void TailscaleToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _sync) return;
        bool enable = TailscaleToggle.IsChecked == true;
        if (_busy) { _sync = true; TailscaleToggle.IsChecked = !enable; _sync = false; return; }
        _busy = true;
        ShowFeedback(SettingsFeedback, enable ? "Настраиваю привязку и правило брандмауэра только для Tailscale…" : "Возвращаю прокси в локальный режим 127.0.0.1…", "Brush.Muted");
        UpdateButtons();
        try
        {
            var before = _host.TgWsProxy.GetState();
            var changed = enable ? _host.TgWsProxy.EnableTailscaleAccess() : _host.TgWsProxy.DisableTailscaleAccess();
            if (!changed.Ok) { ShowFeedback(SettingsFeedback, changed.Message, "Brush.Danger"); return; }
            if (before.Running)
            {
                var restarted = await _host.TgWsProxy.RestartAsync();
                var now = _host.TgWsProxy.GetState();
                if (restarted.Ok && enable)
                    ShowFeedback(SettingsFeedback, $"Готово: прокси работает локально (127.0.0.1:{now.Port}) и в Tailscale по {now.Endpoint}. На телефоне добавьте прокси с этим адресом или выберите новый синхронизированный прокси.", "Brush.Ok");
                else if (restarted.Ok)
                    ShowFeedback(SettingsFeedback, "Готово: доступ из Tailscale отключён. Прокси снова слушает только 127.0.0.1, правило брандмауэра удалено.", "Brush.Ok");
                else
                    ShowFeedback(SettingsFeedback, "Режим доступа сохранён, но автоматический перезапуск не удался: " + restarted.Message + " Нажмите «Перезапустить» или «Запустить прокси».", "Brush.Warn");
            }
            else ShowFeedback(SettingsFeedback, changed.Message + (enable ? " Теперь можно запускать прокси." : ""), "Brush.Ok");
        }
        catch (Exception ex)
        {
            _host.Log.Error("TELEGRAM", "Ошибка переключения доступа из Tailscale: " + ex.Message);
            ShowFeedback(SettingsFeedback, "Не удалось изменить режим доступа: " + ex.Message, "Brush.Danger");
        }
        finally
        {
            _busy = false;
            RefreshStatus();
            UpdateConnectHint(_host.TgWsProxy.GetState(), force: true);
        }
    }

    private void AutoStartToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _sync) return;
        bool enabled = AutoStartToggle.IsChecked == true;
        var r = _host.TgWsProxy.SetAutostart(enabled);
        if (!r.Ok)
        {
            _sync = true; AutoStartToggle.IsChecked = !enabled; _sync = false;
            ShowFeedback(SettingsFeedback, r.Message, "Brush.Danger");
        }
        else ShowFeedback(SettingsFeedback, enabled ? "Готово: прокси будет автоматически запускаться при входе в Windows (в своём трее)." : "Автозапуск Telegram-прокси отключён.", "Brush.Ok");
        RefreshStatus();
    }

    private void TgProxyWatchdogToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _sync) return;
        bool enabled = TgProxyWatchdogToggle.IsChecked == true;
        var st = _host.TgWsProxy.GetState();
        if (enabled && (st.ExternalInstanceRunning || !st.Installed || !st.ConfigOk))
        {
            _sync = true; TgProxyWatchdogToggle.IsChecked = false; _sync = false;
            string reason = st.ExternalInstanceRunning ? "Сейчас работает внешний экземпляр tg-ws-proxy. Сторож управляет только встроенным прокси." : !st.Installed ? "Встроенный прокси ещё не распакован. Запустите Zapret Control Panel или проверьте журнал." : "Конфигурация прокси некорректна. Сохраните порт заново, затем включите сторожа.";
            ShowFeedback(SettingsFeedback, reason, "Brush.Danger");
            return;
        }
        var settings = _host.Bypass.Settings;
        settings.TgProxyWatchdogEnabled = enabled;
        if (enabled) settings.LastTgProxyWatchdogUtc = null;
        settings.LastTgProxyWatchdogResult = enabled ? (st.Running && st.Listening ? "Работает · наблюдение включено" : "Включён · запускаю прокси") : "Выключен";
        _host.Store.Save(settings);
        if (enabled)
        {
            _host.Log.Info("TELEGRAM", st.Running && st.Listening ? "Сторож Telegram-прокси включён: следит за встроенным процессом, до 3 автоперезапусков за 10 минут." : "Сторож Telegram-прокси включён: прокси сейчас остановлен, будет запущен в течение нескольких секунд.");
            ShowFeedback(SettingsFeedback, st.Running && st.Listening ? "Готово: сторож следит за встроенным прокси. При аварийном завершении он перезапустит его и запишет событие в журнал. Ручная остановка сторожа выключит." : "Готово: сторож включён и в течение нескольких секунд автоматически запустит встроенный прокси.", "Brush.Ok");
        }
        else
        {
            _host.Log.Info("TELEGRAM", "Сторож Telegram-прокси выключен пользователем.");
            ShowFeedback(SettingsFeedback, "Сторож Telegram-прокси выключен. Прокси продолжает работать как обычно.", "Brush.Muted");
        }
        RefreshStatus();
    }

    private void BtnOpenTelegram_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var st = _host.TgWsProxy.GetState();
        if (!st.Running || !st.Listening)
        {
            ShowFeedback(ConnectFeedback, "Сначала запустите прокси — Telegram должен принимать соединения на локальном порту.", "Brush.Warn");
            return;
        }
        var r = _host.TgWsProxy.OpenInTelegram();
        ShowFeedback(ConnectFeedback, r.Message, r.Ok ? "Brush.Ok" : "Brush.Warn");
    }

    private void BtnCopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            var st = _host.TgWsProxy.GetState();
            if (st.Link.Length == 0) { ShowFeedback(ConnectFeedback, "Ссылка подключения недоступна: проверьте конфигурацию модуля.", "Brush.Danger"); return; }
            Clipboard.SetText(st.Link);
            ShowFeedback(ConnectFeedback, "Ссылка tg://proxy скопирована. Отправьте её в «Избранное» в Telegram и нажмите — Telegram предложит подключить локальный MTProto-прокси.", "Brush.Ok");
            _host.Log.Info("TELEGRAM", "Ссылка локального MTProto-прокси скопирована в буфер обмена (содержимое не журналируется).");
        }
        catch (Exception ex) { ShowFeedback(ConnectFeedback, "Не удалось скопировать ссылку: " + ex.Message, "Brush.Danger"); }
    }

    private void BtnQrCode_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            var st = _host.TgWsProxy.GetState();
            if (st.Link.Length == 0) { ShowFeedback(ConnectFeedback, "QR-код недоступен: проверьте конфигурацию и при необходимости включите Tailscale.", "Brush.Warn"); return; }
            var qr = TelegramQrCode.Create(st.Link, 8);
            var source = BitmapSource.Create(qr.Width, qr.Height, 96, 96, PixelFormats.Bgra32, null, qr.Bgra, qr.Width * 4);
            source.Freeze();
            _qrWindow?.Close();
            var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 22) };
            panel.Children.Add(new TextBlock { Text = "Подключение Telegram", FontFamily = (FontFamily)Application.Current.FindResource("Font.Display"), FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Res("Brush.Text"), HorizontalAlignment = HorizontalAlignment.Center });
            panel.Children.Add(new TextBlock { Text = st.Endpoint, FontFamily = (FontFamily)Application.Current.FindResource("Font.Mono"), FontSize = 14, Foreground = Res("Brush.Accent"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 16) });
            var image = new Image { Source = source, Width = 286, Height = 286, Stretch = Stretch.Uniform, SnapsToDevicePixels = true };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            panel.Children.Add(new Border { Background = Brushes.White, CornerRadius = new CornerRadius(16), Padding = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Center, Child = image });
            panel.Children.Add(new TextBlock { Text = "Откройте Telegram на телефоне → Настройки → Прокси → сканировать QR-код. Телефон должен быть в том же tailnet при доступе из Tailscale.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = 12.5, LineHeight = 19, Foreground = Res("Brush.TextSoft"), Margin = new Thickness(0, 17, 0, 0) });
            panel.Children.Add(new TextBlock { Text = "QR-код содержит секрет прокси. Не публикуйте его и не показывайте посторонним.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = 11.5, LineHeight = 17, Foreground = Res("Brush.Warn"), Margin = new Thickness(0, 11, 0, 0) });
            var window = new Window
            {
                Title = "Telegram-прокси — QR-код", Owner = Application.Current.MainWindow, Content = panel,
                Width = 390, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false, Background = Res("Brush.HeroIdle"), FontFamily = (FontFamily)Application.Current.FindResource("Font.Ui"),
            };
            window.Closed += (_, _) => { if (ReferenceEquals(_qrWindow, window)) _qrWindow = null; };
            _qrWindow = window;
            window.Show();
            _host.Log.Info("TELEGRAM", $"Показан QR-код подключения для {st.Endpoint} (секрет не журналируется).");
        }
        catch (Exception ex)
        {
            _host.Log.Error("TELEGRAM", "Не удалось построить QR-код: " + ex.Message);
            ShowFeedback(ConnectFeedback, "Не удалось построить QR-код: " + ex.Message, "Brush.Danger");
        }
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = _host.TgWsProxy.LogPath;
            if (!File.Exists(path)) { ShowFeedback(SettingsFeedback, "Журнал модуля появится после первого запуска прокси.", "Brush.Muted"); return; }
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { ShowFeedback(SettingsFeedback, "Не удалось открыть журнал: " + ex.Message, "Brush.Danger"); }
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo { FileName = _host.TgWsProxy.InstallDir, UseShellExecute = true }); }
        catch (Exception ex) { ShowFeedback(SettingsFeedback, "Не удалось открыть папку: " + ex.Message, "Brush.Danger"); }
    }

    private void BtnOpenLicense_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = _host.TgWsProxy.LicensePath;
            if (!File.Exists(path)) { ShowFeedback(SettingsFeedback, "Файл лицензии пока не распакован.", "Brush.Warn"); return; }
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { ShowFeedback(SettingsFeedback, "Не удалось открыть лицензию: " + ex.Message, "Brush.Danger"); }
    }
}
