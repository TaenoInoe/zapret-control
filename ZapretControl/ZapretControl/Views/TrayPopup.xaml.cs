using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ZapretControl.Views;

public sealed class TrayMenuState
{
    public bool BypassRunning { get; set; }
    public bool BypassPaused { get; set; }
    public bool BypassBusy { get; set; }
    public bool AutotuneRunning { get; set; }
    public string StatusText { get; set; } = "";
    public string StatusBrushKey { get; set; } = "Brush.Accent";
    public string StrategyText { get; set; } = "";
    public bool DnsOn { get; set; }
    public bool DnsEnabled { get; set; }
    public string DnsSubtitle { get; set; } = "";
    public bool ProxyOn { get; set; }
    public bool ProxyEnabled { get; set; }
    public string ProxySubtitle { get; set; } = "";
    public bool WatchdogOn { get; set; }
    public bool WatchdogEnabled { get; set; } = true;
    public string WatchdogSubtitle { get; set; } = "";
    public string Notice { get; set; } = "";
    public string NoticeBrushKey { get; set; } = "Brush.Muted";
}

public partial class TrayPopup : Window
{
    private bool _ready;
    private bool _sync;
    public bool PreviewPinned { get; set; }
    public event Action? OpenRequested;
    public event Action? AutotuneRequested;
    public event Action? ExitRequested;
    public event Action? BypassToggleRequested;
    public event Action<TimeSpan>? PauseRequested;
    public event Action? PauseUntilRebootRequested;
    public event Action<bool>? DnsToggleRequested;
    public event Action<bool>? ProxyToggleRequested;
    public event Action<bool>? WatchdogToggleRequested;

    public TrayPopup()
    {
        InitializeComponent();
        VersionText.Text = "v" + AppHost.AppVersion;
        _ready = true;
        Deactivated += (_, _) => { if (!PreviewPinned) Hide(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Hide(); e.Handled = true; } };
    }

    public void SetState(TrayMenuState s)
    {
        if (!_ready) return;
        _sync = true;
        try
        {
            TrayStatusText.Text = s.StatusText;
            TrayStatusDot.Fill = Res(s.StatusBrushKey);
            TrayStatusText.Foreground = Res(s.StatusBrushKey);
            TrayStrategyText.Text = s.StrategyText;
            BtnTrayBypassStart.Visibility = s.BypassRunning ? Visibility.Collapsed : Visibility.Visible;
            BtnTrayBypassStop.Visibility = s.BypassRunning ? Visibility.Visible : Visibility.Collapsed;
            BtnTrayBypassStart.IsEnabled = !s.BypassBusy;
            BtnTrayBypassStop.IsEnabled = !s.BypassBusy;
            TxtTrayBypassStart.Text = s.BypassPaused ? "Продолжить обход" : "Запустить обход";
            TrayPausePanel.Visibility = s.BypassRunning && !s.BypassBusy ? Visibility.Visible : Visibility.Collapsed;
            BtnPause15.IsEnabled = BtnPause60.IsEnabled = BtnPauseReboot.IsEnabled = !s.BypassBusy;
            BtnTrayAutotune.IsEnabled = !s.BypassBusy && !s.AutotuneRunning;
            DnsToggle.IsChecked = s.DnsOn;
            DnsToggle.IsEnabled = s.DnsEnabled;
            DnsSubtitle.Text = s.DnsSubtitle;
            ProxyToggle.IsChecked = s.ProxyOn;
            ProxyToggle.IsEnabled = s.ProxyEnabled;
            ProxySubtitle.Text = s.ProxySubtitle;
            WatchdogToggle.IsChecked = s.WatchdogOn;
            WatchdogToggle.IsEnabled = s.WatchdogEnabled;
            WatchdogSubtitle.Text = s.WatchdogSubtitle;
            TrayNotice.Text = s.Notice;
            TrayNotice.Foreground = Res(s.NoticeBrushKey);
            TrayNotice.Visibility = string.IsNullOrWhiteSpace(s.Notice) ? Visibility.Collapsed : Visibility.Visible;
        }
        finally { _sync = false; }
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    private void Bypass_Click(object sender, RoutedEventArgs e) { if (!_sync) BypassToggleRequested?.Invoke(); }
    private void Pause15_Click(object sender, RoutedEventArgs e) { if (!_sync) PauseRequested?.Invoke(TimeSpan.FromMinutes(15)); }
    private void Pause60_Click(object sender, RoutedEventArgs e) { if (!_sync) PauseRequested?.Invoke(TimeSpan.FromHours(1)); }
    private void PauseReboot_Click(object sender, RoutedEventArgs e) { if (!_sync) PauseUntilRebootRequested?.Invoke(); }
    private void Autotune_Click(object sender, RoutedEventArgs e) { if (!_sync) AutotuneRequested?.Invoke(); }
    private void Open_Click(object sender, RoutedEventArgs e) { if (!_sync) OpenRequested?.Invoke(); }
    private void Exit_Click(object sender, RoutedEventArgs e) { if (!_sync) ExitRequested?.Invoke(); }
    private void DnsToggle_Changed(object sender, RoutedEventArgs e) { if (_ready && !_sync) DnsToggleRequested?.Invoke(DnsToggle.IsChecked == true); }
    private void ProxyToggle_Changed(object sender, RoutedEventArgs e) { if (_ready && !_sync) ProxyToggleRequested?.Invoke(ProxyToggle.IsChecked == true); }
    private void WatchdogToggle_Changed(object sender, RoutedEventArgs e) { if (_ready && !_sync) WatchdogToggleRequested?.Invoke(WatchdogToggle.IsChecked == true); }
}
