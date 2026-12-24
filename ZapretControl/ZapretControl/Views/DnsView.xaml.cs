using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Collections.ObjectModel;
using ZapretControl.Services;

namespace ZapretControl.Views;

public partial class DnsView : UserControl
{
    private readonly AppHost _host;
    private DnsStatus _dns = new();
    private string _selectedId = "google-cloudflare";
    private bool _busy;
    private bool _ready;
    private bool _diagBusy;
    private readonly ObservableCollection<DnsDiagItem> _diagRows = new();
    private readonly DnsDiagnosticsService _diagService = new();

    public DnsView(AppHost host)
    {
        InitializeComponent();
        _host = host;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(DnsDiagSummary, System.Windows.Automation.AutomationLiveSetting.Polite);
        DnsDiagList.ItemsSource = _diagRows;
        var saved = DnsService.FindPreset(host.Bypass.Settings.DnsPreset)?.Id ?? "google-cloudflare";
        _selectedId = saved;
        PresetGoogleCloudflare.IsChecked = saved == "google-cloudflare";
        PresetGoogle.IsChecked = saved == "google";
        PresetCloudflare.IsChecked = saved == "cloudflare";
        _ready = true;
        UpdatePresetHint();
        AccentTheme.Changed += () => { if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(() => { if (_dns.Adapters.Count > 0 || !string.IsNullOrEmpty(_dns.DohMode)) ApplyStatus(); })); };
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    private sealed class DnsDiagItem
    {
        public string Title { get; set; } = "";
        public string Endpoint { get; set; } = "";
        public string Status { get; set; } = "";
        public string Latency { get; set; } = "";
        public Brush StatusBrush { get; set; } = Brushes.Gray;
    }

    private async void BtnDnsDiag_Click(object sender, RoutedEventArgs e) => await RunDnsDiagnosticsAsync();

    private async Task RunDnsDiagnosticsAsync()
    {
        if (_diagBusy) return;
        _diagBusy = true;
        BtnDnsDiag.IsEnabled = false; BtnDnsDiagText.Text = "Проверяю…";
        _diagRows.Clear(); DnsDiagAdvice.Visibility = Visibility.Collapsed; DnsDiagTime.Visibility = Visibility.Collapsed;
                    DnsDiagSummary.Text = "Проверяю Google и Cloudflare через DoH, DoT/853 и UDP/53. Настройки не изменяются…";
        try
        {
            if (_dns.Adapters.Count == 0 && string.IsNullOrEmpty(_dns.DohMode)) { _dns = await _host.Dns.QueryStatusAsync(_selectedId); ApplyStatus(); }
            var report = await _diagService.RunAsync(_dns);
            _diagRows.Clear();
            foreach (var row in report.Rows)
            {
                _diagRows.Add(new DnsDiagItem
                {
                    Title = row.Title, Endpoint = row.Endpoint, Status = row.Ok ? row.Status : row.Status,
                    Latency = row.Ok ? $"{row.LatencyMs} мс" : "—", StatusBrush = Res(row.Ok ? "Brush.Ok" : "Brush.Danger"),
                });
            }
                        DnsDiagSummary.Text = Localizer.IsEnglish ? report.SummaryEn : report.Summary;
            DnsDiagAdvice.Text = report.Advice; DnsDiagAdvice.Visibility = Visibility.Visible;
            DnsDiagTime.Text = $"Проверено {report.CheckedAtLocal:HH:mm:ss} · только диагностика, DNS-настройки не менялись"; DnsDiagTime.Visibility = Visibility.Visible;
            _host.Log.Info("DNS", $"Диагностика: {report.Summary} {string.Join("; ", report.Rows.Select(r => $"{r.Title}: {(r.Ok ? $"{r.LatencyMs} мс" : r.Status)}"))}");
        }
        catch (Exception ex)
        {
            DnsDiagSummary.Text = "Не удалось выполнить проверку: " + ex.Message;
            _host.Log.Warn("DNS", "Ошибка диагностики DNS: " + ex.Message);
        }
        finally
        {
            _diagBusy = false; BtnDnsDiag.IsEnabled = true; BtnDnsDiagText.Text = "Проверить";
        }
    }

    public async Task OnShownAsync() => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_busy) return;
        _dns = await _host.Dns.QueryStatusAsync(_selectedId);
        ApplyStatus();
    }

    private static bool SameServers(List<string> a, List<string> b)
        => a.Count == b.Count && new HashSet<string>(a, StringComparer.OrdinalIgnoreCase).SetEquals(b);

    private void UpdatePresetHint()
    {
        var p = DnsService.FindPreset(_selectedId) ?? DnsService.Presets[0];
        PresetHintText.Text = $"{string.Join("  ·  ", p.Servers)} · {p.Subtitle}";
    }

    private void ApplyStatus()
    {
        var preset = DnsService.FindPreset(_selectedId) ?? DnsService.Presets[0];
        bool hasAdapter = _dns.Adapters.Count > 0;
        bool allStatic = hasAdapter && _dns.Adapters.All(a => a.IsStatic);
        bool matches = hasAdapter && _dns.Adapters.All(a => SameServers(a.Servers, preset.Servers));
        var primary = _dns.Adapters.FirstOrDefault();
        AdaptersList.ItemsSource = _dns.Adapters.Select(a => new DnsAdapterViewItem
        {
            Name = a.Name, Description = a.Description, ServersText = a.ServersText, SourceLabel = a.SourceLabel, IsStatic = a.IsStatic,
        }).ToList();
        AdaptersEmptyText.Visibility = hasAdapter ? Visibility.Collapsed : Visibility.Visible;
        CurrentServersText.Text = primary is null ? "—" : primary.Servers.Count > 0 ? string.Join("   ·   ", primary.Servers) : "Автоматически";
        CurrentAdapterText.Text = primary is null ? "Активный адаптер не найден" : $"{primary.Name}  ·  {(primary.IsStatic ? "статические DNS на ПК" : "DNS получены от роутера по DHCP")}";
        DohValueText.Text = _dns.DohEnabled ? "включён Windows" : "выключен";
        DohValueText.Foreground = Res(_dns.DohEnabled ? "Brush.Ok" : "Brush.Muted");

        if (_dns.IsManagedOnPc && matches)
        {
            DnsStatePill.Background = Res("Brush.AccentSoft"); DnsStatePill.BorderBrush = Res("Brush.AccentBorder");
            DnsStatePillText.Foreground = Res("Brush.Accent"); DnsStatePillText.Text = "АКТИВЕН НА ПК";
            DnsHeroTitle.Text = "Защищённый DNS включён";
            DnsHeroSub.Text = $"{preset.Title}: адреса закреплены на адаптере «{primary?.Name}», DNS-over-HTTPS разрешён. Настройка действует для всех приложений на компьютере.";
            BtnApplyText.Text = "Применить заново";
        }
        else if (!hasAdapter)
        {
            DnsStatePill.Background = Res("Brush.DangerSoft"); DnsStatePill.BorderBrush = new SolidColorBrush(Color.FromRgb(99, 45, 58));
            DnsStatePillText.Foreground = Res("Brush.Danger"); DnsStatePillText.Text = "НЕТ СЕТИ";
            DnsHeroTitle.Text = "Активный адаптер не найден";
            DnsHeroSub.Text = "Подключитесь к сети и обновите состояние. DNS можно настроить только на работающем адаптере с IPv4-шлюзом.";
            BtnApplyText.Text = "Включить DNS на ПК";
        }
        else if (allStatic && !_dns.DohEnabled)
        {
            DnsStatePill.Background = Res("Brush.WarnSoft"); DnsStatePill.BorderBrush = new SolidColorBrush(Color.FromRgb(86, 67, 42));
            DnsStatePillText.Foreground = Res("Brush.Warn"); DnsStatePillText.Text = "DoH ВЫКЛЮЧЕН";
            DnsHeroTitle.Text = "DNS задан, шифрование выключено";
            DnsHeroSub.Text = "Адреса серверов уже статические, но Windows не разрешает DNS-over-HTTPS. Нажмите «Включить» — приложение включит DoH и проверит выбранный профиль.";
            BtnApplyText.Text = "Включить DNS на ПК";
        }
        else if (allStatic)
        {
            DnsStatePill.Background = Res("Brush.InfoSoft"); DnsStatePill.BorderBrush = new SolidColorBrush(Color.FromRgb(37, 67, 87));
            DnsStatePillText.Foreground = Res("Brush.Info"); DnsStatePillText.Text = "ДРУГОЙ ПРОФИЛЬ";
            DnsHeroTitle.Text = "На ПК задан другой DNS";
            DnsHeroSub.Text = $"Сейчас используются серверы {string.Join(", ", primary?.Servers ?? new List<string>())}. Чтобы переключиться на «{preset.Title}», нажмите «Включить DNS на ПК».";
            BtnApplyText.Text = "Включить DNS на ПК";
        }
        else
        {
            DnsStatePill.Background = Res("Brush.SurfaceAlt"); DnsStatePill.BorderBrush = Res("Brush.Border");
            DnsStatePillText.Foreground = Res("Brush.Muted"); DnsStatePillText.Text = "НЕ ЗАКРЕПЛЁН НА ПК";
            DnsHeroTitle.Text = "DNS приходит от роутера";
            DnsHeroSub.Text = "Сейчас адреса выдаёт маршрутизатор по DHCP. Включите профиль — DNS будет закреплён на компьютере и переключится на DNS-over-HTTPS.";
            BtnApplyText.Text = "Включить DNS на ПК";
        }
        PreviewText.Text = primary is null ? "Нет активного адаптера" : $"«{primary.Name}»   →   {string.Join("  ·  ", preset.Servers)}   ·   статически   ·   DoH включён";
        BtnApply.IsEnabled = !_busy && hasAdapter;
        BtnRestore.IsEnabled = !_busy && hasAdapter && (_host.Bypass.Settings.DnsBackup is not null || _dns.Adapters.Any(a => a.IsStatic));
        BtnRefresh.IsEnabled = !_busy;
    }

    private void Preset_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var id = (sender as FrameworkElement)?.Tag as string;
        if (DnsService.FindPreset(id ?? "") is null) return;
        _selectedId = id!;
        _host.Bypass.Settings.DnsPreset = _selectedId;
        _host.Store.Save(_host.Bypass.Settings);
        UpdatePresetHint();
        ApplyStatus();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        PresetGoogleCloudflare.IsEnabled = !busy; PresetGoogle.IsEnabled = !busy; PresetCloudflare.IsEnabled = !busy;
        BtnApply.IsEnabled = !busy;
        BtnRestore.IsEnabled = !busy;
        BtnRefresh.IsEnabled = !busy;
    }

    private void Feedback(string text, string brushKey)
    {
        DnsFeedback.Text = text; DnsFeedback.Foreground = Res(brushKey); DnsFeedback.Visibility = Visibility.Visible;
    }

    private async void BtnApply_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var preset = DnsService.FindPreset(_selectedId);
        if (preset is null) return;
        SetBusy(true); DnsFeedback.Visibility = Visibility.Collapsed;
        BtnApplyText.Text = "Применяю настройки…";
        try
        {
            var r = await _host.Dns.ApplyPresetAsync(preset.Id, _host.Bypass.Settings, _host.Store);
            _dns = await _host.Dns.QueryStatusAsync(_selectedId);
            SetBusy(false);
            if (r.Ok) { DnsFeedback.Text = $"Готово: {preset.Title} включён на ПК, DoH разрешён, кэш DNS очищен."; DnsFeedback.Foreground = Res("Brush.Ok"); }
            else { DnsFeedback.Text = r.Message; DnsFeedback.Foreground = Res("Brush.Danger"); }
            DnsFeedback.Visibility = Visibility.Visible;
            ApplyStatus();
        }
        catch (Exception ex)
        {
            _host.Log.Error("DNS", "Ошибка применения: " + ex.Message);
            SetBusy(false); ApplyStatus();
            Feedback("Не удалось применить DNS: " + ex.Message, "Brush.Danger");
        }
    }

    private async void BtnRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true); DnsFeedback.Visibility = Visibility.Collapsed;
        try
        {
            var r = await _host.Dns.RestoreAutomaticAsync(_host.Bypass.Settings, _host.Store);
            _dns = await _host.Dns.QueryStatusAsync(_selectedId);
            SetBusy(false); ApplyStatus();
            Feedback(r.Ok ? "DNS снова получается автоматически от роутера." : r.Message, r.Ok ? "Brush.Ok" : "Brush.Danger");
        }
        catch (Exception ex)
        {
            _host.Log.Error("DNS", "Ошибка восстановления: " + ex.Message);
            SetBusy(false); ApplyStatus(); Feedback("Не удалось вернуть автоматический DNS: " + ex.Message, "Brush.Danger");
        }
    }

    private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        DnsFeedback.Visibility = Visibility.Collapsed;
        await RefreshAsync();
    }
}

public sealed class DnsAdapterViewItem
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string ServersText { get; set; } = "";
    public string SourceLabel { get; set; } = "";
    public bool IsStatic { get; set; }
}
