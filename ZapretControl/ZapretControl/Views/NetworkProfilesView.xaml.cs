using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ZapretControl.Services;

namespace ZapretControl.Views;

public partial class NetworkProfilesView : UserControl
{
    private readonly AppHost _host;
    private readonly ObservableCollection<NetworkProfileRow> _rows = new();
    private readonly List<StrategyDescriptor> _strategies;
    private NetworkContext? _context;
    private bool _ready;
    private bool _sync;
    private bool _detecting;

    public event Action<NetworkProfile, NetworkContext>? ApplyRequested;
    public event Action? ProfilesChanged;

    public NetworkProfilesView(AppHost host)
    {
        InitializeComponent();
        _host = host;
        ProfilesList.ItemsSource = _rows;
        _strategies = _host.Bypass.ScanStrategies();
        StrategyBox.ItemsSource = _strategies;
        DnsModeBox.ItemsSource = new[]
        {
            new Choice("keep", "Не менять DNS"), new Choice("preset", "Включить выбранный DNS-профиль на ПК"), new Choice("automatic", "Вернуть автоматический DNS"),
        };
        DnsModeBox.SelectedValue = "keep";
        DnsPresetBox.ItemsSource = DnsService.Presets;
        var settings = _host.Bypass.Settings;
        DnsPresetBox.SelectedValue = DnsService.FindPreset(settings.DnsPreset)?.Id ?? DnsService.Presets[0].Id;
        TgModeBox.ItemsSource = new[]
        {
            new Choice("keep", "Не менять"), new Choice("start", "Запустить встроенный прокси"), new Choice("stop", "Остановить встроенный прокси"),
        };
        TgModeBox.SelectedValue = "keep";
        DnsPresetBox.IsEnabled = false;
        AutoToggle.IsChecked = settings.NetworkProfilesEnabled;
        _ready = true;
        RefreshList();
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    private sealed record Choice(string Value, string Label) { public override string ToString() => Label; }

    private sealed class NetworkProfileRow
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string NetworkLine { get; set; } = "";
        public string StrategyLine { get; set; } = "";
        public string DnsLine { get; set; } = "";
        public string TelegramLine { get; set; } = "";
        public string StateLabel { get; set; } = "";
        public Brush StateBrush { get; set; } = Brushes.Gray;
        public string LastResult { get; set; } = "";
        public Visibility LastResultVisibility { get; set; } = Visibility.Visible;
        public bool CanApply { get; set; }
        public string ToggleLabel { get; set; } = "";
    }

    public async Task OnShownAsync()
    {
        _ready = false;
        AutoToggle.IsChecked = _host.Bypass.Settings.NetworkProfilesEnabled;
        _ready = true;
        await DetectAndRefreshAsync();
    }

    private async Task DetectAndRefreshAsync()
    {
        if (_detecting) return;
        _detecting = true;
        try { UpdateContext(await _host.NetworkContext.DetectAsync()); }
        finally { _detecting = false; }
    }

    /// <summary>Called on the UI dispatcher by the main window when its periodic detection returns.</summary>
    public void UpdateContext(NetworkContext? context)
    {
        bool keyChanged = _context?.Key != context?.Key;
        _context = context;
        if (context is null)
        {
            CurrentNameText.Text = "Активная сеть не определена";
            CurrentMetaText.Text = "Нет физического подключения с IPv4-шлюзом или сеть ещё не готова. Сохранённые профили не меняются.";
            CurrentProfileText.Text = "Автопереключение ждёт появления сети.";
            CurrentStateText.Text = "";
        }
        else
        {
            var matched = NetworkProfilePolicy.Match(_host.Bypass.Settings.NetworkProfiles, context.Key);
            CurrentNameText.Text = context.Label;
            CurrentMetaText.Text = $"{context.InterfaceKind} · {context.AdapterLabel} · шлюз {context.Gateway}" + (context.GatewayMac.Length > 0 ? $" · {context.GatewayMac}" : "") + $" · локальный ключ {context.Key[..8]}…";
            CurrentProfileText.Text = matched is null ? "Профиль для этой сети пока не сохранён." : $"Профиль: «{matched.Name}»" + (matched.Enabled ? "" : " · выключен");
            CurrentStateText.Text = _host.Bypass.Settings.LastNetworkProfileResult;
        }
        if (!_ready) return;
        _sync = true; AutoToggle.IsChecked = _host.Bypass.Settings.NetworkProfilesEnabled; _sync = false;
        if (keyChanged || context is null) { FillDefaultsFromActive(); RefreshList(); }
    }

    /// <summary>Lightweight refresh invoked by the two-second status heartbeat; no network probes are started here.</summary>
    public void RefreshLive()
    {
        if (!_ready) return;
        _sync = true; AutoToggle.IsChecked = _host.Bypass.Settings.NetworkProfilesEnabled; _sync = false;
        CurrentStateText.Text = _host.Bypass.Settings.LastNetworkProfileResult;
    }

    private void FillDefaultsFromActive()
    {
        var settings = _host.Bypass.Settings;
        if (string.IsNullOrWhiteSpace(ProfileNameBox.Text) || _context is not null)
            ProfileNameBox.Text = _context is null ? "" : _context.Label + " — профиль";
        StrategyBox.SelectedItem = _strategies.FirstOrDefault(s => s.EngineId == settings.ActiveEngineId && s.FileName.Equals(settings.ActiveStrategy, StringComparison.OrdinalIgnoreCase)) ?? _strategies.FirstOrDefault();
        DnsModeBox.SelectedValue = "keep";
        TgModeBox.SelectedValue = "keep";
    }

    private void RefreshList()
    {
        var settings = _host.Bypass.Settings;
        var strategies = _strategies;
        _rows.Clear();
        foreach (var p in (settings.NetworkProfiles ?? new()).OrderByDescending(p => _context is not null && p.NetworkKey.Equals(_context.Key, StringComparison.OrdinalIgnoreCase)).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            bool current = _context is not null && p.NetworkKey.Equals(_context.Key, StringComparison.OrdinalIgnoreCase);
            string dns = NetworkProfilePolicy.NormalizeDnsMode(p.DnsMode) switch
            {
                "preset" => "DNS: включить " + (DnsService.FindPreset(p.DnsPresetId)?.Title ?? $"неизвестный профиль {p.DnsPresetId}"),
                "automatic" => "DNS: вернуть автоматический",
                _ => "DNS: не менять",
            };
            string tg = NetworkProfilePolicy.NormalizeTelegramMode(p.TelegramMode) switch { "start" => "Telegram-прокси: запустить", "stop" => "Telegram-прокси: остановить", _ => "Telegram-прокси: не менять" };
            string when = p.LastAppliedUtc.HasValue ? p.LastAppliedUtc.Value.ToLocalTime().ToString("dd.MM HH:mm") + " · " : "";
            _rows.Add(new NetworkProfileRow
            {
                Id = p.Id, Name = p.Name, NetworkLine = $"Сеть: {p.NetworkLabel} · {p.AdapterLabel}",
                StrategyLine = "Обход: " + NetworkProfilePolicy.StrategyLabel(p, strategies), DnsLine = dns, TelegramLine = tg,
                StateLabel = !p.Enabled ? "ВЫКЛЮЧЕН" : current ? "АКТИВНАЯ СЕТЬ" : "СОХРАНЁН",
                StateBrush = Res(!p.Enabled ? "Brush.Warn" : current ? "Brush.Accent" : "Brush.Muted"),
                LastResult = string.IsNullOrWhiteSpace(p.LastResult) ? "Ещё не применялся." : when + p.LastResult,
                CanApply = p.Enabled && current, ToggleLabel = p.Enabled ? "Выключить" : "Включить",
            });
        }
        bool empty = _rows.Count == 0;
        ProfilesEmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ProfilesList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Show(TextBlock target, string text, string brushKey)
    {
        target.Text = text; target.Foreground = Res(brushKey); target.Visibility = Visibility.Visible;
    }

    public void ShowMessage(string text, bool ok) => Show(ListFeedback, text, ok ? "Brush.Ok" : "Brush.Warn");

    private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        Show(FormFeedback, "Определяю активную сеть…", "Brush.Muted");
        await DetectAndRefreshAsync();
        Show(FormFeedback, _context is null ? "Активная физическая сеть с IPv4-шлюзом не найдена." : $"Активная сеть: «{_context.Label}».", _context is null ? "Brush.Warn" : "Brush.Ok");
    }

    private void AutoToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _sync) return;
        bool enabled = AutoToggle.IsChecked == true;
        var settings = _host.Bypass.Settings;
        settings.NetworkProfilesEnabled = enabled;
        settings.LastNetworkProfileUtc = enabled ? DateTime.UtcNow : settings.LastNetworkProfileUtc;
        settings.LastNetworkProfileResult = enabled ? "Автопереключение включено — жду определения активной сети." : "Автопереключение выключено. Сохранённые профили не применяются автоматически.";
        _host.Store.Save(settings);
        _host.Log.Info("СЕТЬ", enabled ? "Автопереключение сетевых профилей включено." : "Автопереключение сетевых профилей выключено.");
        Show(AutoFeedback, enabled ? "Готово: при входе в сохранённую сеть её профиль будет применён один раз. Незнакомая сеть останется без изменений." : "Автопереключение выключено. Профили сохранены и доступны для ручного «Применить».", enabled ? "Brush.Ok" : "Brush.Muted");
        ProfilesChanged?.Invoke();
        RefreshList();
    }

    private void DnsModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DnsPresetBox is not null) DnsPresetBox.IsEnabled = DnsModeBox?.SelectedValue as string == "preset";
    }

    private void BtnSaveProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null) { Show(FormFeedback, "Сначала определи активную сеть — профиль привязывается только к реальному подключению.", "Brush.Warn"); return; }
        if (StrategyBox.SelectedItem is not StrategyDescriptor strategy) { Show(FormFeedback, "Выбери стратегию обхода.", "Brush.Warn"); return; }
        string dnsMode = NetworkProfilePolicy.NormalizeDnsMode(DnsModeBox.SelectedValue as string);
        string presetId = dnsMode == "preset" ? DnsPresetBox.SelectedValue as string ?? "" : "";
        if (dnsMode == "preset" && DnsService.FindPreset(presetId) is null) { Show(FormFeedback, "Выбери DNS-профиль для включения.", "Brush.Warn"); return; }
        var settings = _host.Bypass.Settings;
        settings.NetworkProfiles ??= new();
        var existing = settings.NetworkProfiles.FirstOrDefault(p => p.NetworkKey.Equals(_context.Key, StringComparison.OrdinalIgnoreCase));
        if (existing is null) { existing = new NetworkProfile { Id = Guid.NewGuid().ToString("N"), NetworkKey = _context.Key }; settings.NetworkProfiles.Add(existing); }
        existing.Name = string.IsNullOrWhiteSpace(ProfileNameBox.Text) ? _context.Label + " — профиль" : ProfileNameBox.Text.Trim();
        existing.NetworkLabel = _context.Label; existing.AdapterLabel = _context.AdapterLabel;
        existing.EngineId = strategy.EngineId; existing.StrategyFileName = strategy.FileName;
        existing.DnsMode = dnsMode; existing.DnsPresetId = presetId;
        existing.TelegramMode = NetworkProfilePolicy.NormalizeTelegramMode(TgModeBox.SelectedValue as string);
        existing.Enabled = true; existing.LastAppliedUtc = null; existing.LastResult = "";
        _host.Store.Save(settings);
        _host.Log.Info("СЕТЬ", $"Сетевой профиль сохранён: «{existing.Name}» для «{_context.Label}» · {strategy.FileName} · DNS {existing.DnsMode} · Telegram {existing.TelegramMode}.");
        Show(FormFeedback, $"Профиль «{existing.Name}» сохранён для сети «{_context.Label}». Нажми «Применить», чтобы использовать его сейчас, или включи автопереключение.", "Brush.Ok");
        RefreshList();
        ProfilesChanged?.Invoke();
    }

    private void BtnApply_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id } || _context is null) return;
        var profile = _host.Bypass.Settings.NetworkProfiles.FirstOrDefault(p => p.Id == id);
        if (profile is null) return;
        Show(ListFeedback, "Применяю профиль…", "Brush.Muted");
        ApplyRequested?.Invoke(profile, _context);
    }

    private void BtnToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id }) return;
        var p = _host.Bypass.Settings.NetworkProfiles.FirstOrDefault(x => x.Id == id);
        if (p is null) return;
        p.Enabled = !p.Enabled;
        _host.Store.Save(_host.Bypass.Settings);
        _host.Log.Info("СЕТЬ", $"Сетевой профиль «{p.Name}» {(p.Enabled ? "включён" : "выключен")}.");
        Show(ListFeedback, p.Enabled ? $"Профиль «{p.Name}» включён." : $"Профиль «{p.Name}» выключен и не будет применяться автоматически.", p.Enabled ? "Brush.Ok" : "Brush.Muted");
        RefreshList(); ProfilesChanged?.Invoke();
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id }) return;
        var settings = _host.Bypass.Settings;
        var p = settings.NetworkProfiles.FirstOrDefault(x => x.Id == id);
        if (p is null) return;
        var answer = UiTranslator.MsgBox($"Удалить сетевой профиль «{p.Name}»?\n\nСетевые настройки и выбранная сейчас стратегия останутся как есть; перестанет применяться только сохранённый профиль.", "Профили сети", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        settings.NetworkProfiles.Remove(p);
        _host.Store.Save(settings);
        _host.Log.Info("СЕТЬ", $"Сетевой профиль «{p.Name}» удалён.");
        Show(ListFeedback, $"Профиль «{p.Name}» удалён. Текущие настройки не изменялись.", "Brush.Muted");
        RefreshList(); ProfilesChanged?.Invoke();
    }
}
