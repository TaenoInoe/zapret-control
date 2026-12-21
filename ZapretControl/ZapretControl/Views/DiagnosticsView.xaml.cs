using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ZapretControl.Services;

namespace ZapretControl.Views;

public partial class DiagnosticsView : UserControl
{
    private readonly AppHost _host;
    private bool _ready;
    private bool _busy;
    private bool _reportBusy;
    private string _engineId;
    private string _reportPath = "";

    public DiagnosticsView(AppHost host)
    {
        InitializeComponent();
        _host = host;
        var available = host.Bypass.Engines.Where(e => e.IsAvailable).ToList();
        _engineId = available.Any(e => e.Id.Equals(host.Bypass.Settings.ActiveEngineId, StringComparison.OrdinalIgnoreCase))
            ? host.Bypass.Settings.ActiveEngineId : available.FirstOrDefault()?.Id ?? "modern-2.0.0";
        EngineModern.IsChecked = _engineId == "modern-2.0.0";
        EngineClassic.IsChecked = _engineId == "classic-1.9.9d";
        _ready = true;
        LoadOptions();
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    public Task OnShownAsync()
    {
        if (!_busy) LoadOptions(hideFeedback: false);
        return Task.CompletedTask;
    }

    private EngineInfo? CurrentEngine => _host.Bypass.Engines.FirstOrDefault(e => e.Id == _engineId && e.IsAvailable);

    private void Engine_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if ((sender as FrameworkElement)?.Tag is not string id || id == _engineId) return;
        _engineId = id;
        OptionsFeedback.Visibility = Visibility.Collapsed;
        LoadOptions();
    }

    private void LoadOptions(bool hideFeedback = true)
    {
        var engine = CurrentEngine;
        if (engine is null) return;
        var state = _host.KernelOptions.Read(engine);
        SetChecked(GameOff, GameAll, GameTcp, GameUdp, state.GameFilterMode);
        SetChecked(WsOff, WsDisorder, WsDisorder2, WsFake, state.YoutubeWsMode);
        SetChecked(IpLoaded, IpAny, IpNone, state.IpSetMode);
        TcpRangeBox.Text = state.GameTcpRange;
        UdpRangeBox.Text = state.GameUdpRange;
        bool modern = state.SupportsYoutubeWs;
        YoutubeSeparator.Visibility = YoutubePanelContent.Visibility = modern ? Visibility.Visible : Visibility.Collapsed;
        bool active = engine.Id.Equals(_host.Bypass.Settings.ActiveEngineId, StringComparison.OrdinalIgnoreCase);
            SelectedEngineHint.Text = active ? $"{engine.Name} {engine.Version} · активно сейчас · параметры действуют" : $"{engine.Name} {engine.Version} · не активно · изменения сохранятся до запуска его стратегии";
        if (hideFeedback) OptionsFeedback.Visibility = Visibility.Collapsed;
    }

    private static void SetChecked(RadioButton a, RadioButton b, RadioButton c, RadioButton d, string tag)
    {
        foreach (var r in new[] { a, b, c, d }) r.IsChecked = string.Equals(r.Tag as string, tag, StringComparison.OrdinalIgnoreCase);
    }

    private static void SetChecked(RadioButton a, RadioButton b, RadioButton c, string tag)
    {
        foreach (var r in new[] { a, b, c }) r.IsChecked = string.Equals(r.Tag as string, tag, StringComparison.OrdinalIgnoreCase);
    }

    private static string CheckedTag(params RadioButton[] buttons) => buttons.FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? "";

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BtnApply.IsEnabled = BtnReload.IsEnabled = EngineModern.IsEnabled = EngineClassic.IsEnabled = !busy;
        foreach (var r in new[] { GameOff, GameAll, GameTcp, GameUdp, WsOff, WsDisorder, WsDisorder2, WsFake, IpLoaded, IpAny, IpNone }) r.IsEnabled = !busy;
        TcpRangeBox.IsEnabled = UdpRangeBox.IsEnabled = !busy;
    }

    private void ShowOptionFeedback(string text, string brushKey)
    {
        OptionsFeedback.Text = text;
        OptionsFeedback.Foreground = Res(brushKey);
        OptionsFeedback.Visibility = Visibility.Visible;
    }

    private async void BtnApply_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var engine = CurrentEngine;
        if (engine is null) { ShowOptionFeedback("Выбранное ядро недоступно.", "Brush.Danger"); return; }
        SetBusy(true);
        OptionsFeedback.Visibility = Visibility.Collapsed;
        try
        {
            var saved = _host.KernelOptions.Save(engine, CheckedTag(GameOff, GameAll, GameTcp, GameUdp), TcpRangeBox.Text, UdpRangeBox.Text, CheckedTag(WsOff, WsDisorder, WsDisorder2, WsFake), CheckedTag(IpLoaded, IpAny, IpNone));
            if (!saved.Ok) { ShowOptionFeedback(saved.Message, "Brush.Danger"); return; }
            LoadOptions(hideFeedback: false);
            var settings = _host.Bypass.Settings;
            bool active = engine.Id.Equals(settings.ActiveEngineId, StringComparison.OrdinalIgnoreCase);
            var status = _host.Bypass.GetStatus();
            if (active && status.Running)
            {
                ShowOptionFeedback("Настройки сохранены. Перезапускаю службу, чтобы они уже действовали…", "Brush.Muted");
                var r = await _host.Bypass.RestartAsync();
                if (r.Ok) ShowOptionFeedback($"Готово: переключатели {engine.Name} {engine.Version} сохранены и применены. Служба перезапущена, изменения уже действуют.", "Brush.Ok");
                else ShowOptionFeedback("Настройки сохранены, но служба не перезапустилась: " + r.Message + " Запустите обход вручную из раздела «Стратегии».", "Brush.Warn");
            }
            else if (active)
                ShowOptionFeedback("Готово: настройки сохранены. Служба сейчас остановлена — они применятся при следующем запуске обхода.", "Brush.Ok");
            else
            ShowOptionFeedback($"Готово: настройки сохранены для {engine.Name} {engine.Version}. Это не переключает активное ядро: сейчас работает другое. Изменения применятся при запуске стратегии выбранного ядра.", "Brush.Ok");
        }
        catch (Exception ex)
        {
            _host.Log.Error("ЯДРО", "Ошибка применения переключателей: " + ex.Message);
            ShowOptionFeedback("Не удалось применить настройки: " + ex.Message, "Brush.Danger");
        }
        finally { SetBusy(false); }
    }

    private void BtnReload_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        LoadOptions();
    }

    private async void BtnReport_Click(object sender, RoutedEventArgs e)
    {
        if (_reportBusy) return;
        _reportBusy = true;
        BtnReport.IsEnabled = false;
        BtnReportText.Text = "Собираю отчёт…";
        ReportStatus.Foreground = Res("Brush.Muted");
        ReportStatus.Text = "Проверяю ядра, DNS и доступность целей. Обычно занимает несколько секунд…";
        try
        {
            string path = await _host.SupportReport.CreateAsync();
            _reportPath = path;
            ReportPathText.Text = path;
            ReportPathPanel.Visibility = Visibility.Visible;
            ReportButtons.Visibility = Visibility.Visible;
            ReportStatus.Foreground = Res("Brush.Ok");
            ReportStatus.Text = "Готово: диагностический отчёт создан. Отправьте этот zip доверенному хосту — токенов и содержимого ваших списков внутри нет.";
        }
        catch (Exception ex)
        {
            _host.Log.Error("ДИАГНОСТИКА", "Не удалось собрать отчёт: " + ex.Message);
            ReportStatus.Foreground = Res("Brush.Danger");
            ReportStatus.Text = "Не удалось собрать отчёт: " + ex.Message;
        }
        finally
        {
            _reportBusy = false;
            BtnReport.IsEnabled = true;
            BtnReportText.Text = "Собрать диагностический отчёт";
        }
    }

    private void BtnOpenReports_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_host.SupportReport.ReportsDir);
            if (File.Exists(_reportPath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_reportPath}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo { FileName = _host.SupportReport.ReportsDir, UseShellExecute = true });
        }
        catch (Exception ex) { ReportStatus.Text = "Не удалось открыть папку: " + ex.Message; ReportStatus.Foreground = Res("Brush.Danger"); }
    }

    private void BtnCopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (_reportPath.Length == 0) return;
        try { Clipboard.SetText(_reportPath); ReportStatus.Text = "Путь к отчёту скопирован в буфер обмена."; ReportStatus.Foreground = Res("Brush.Ok"); }
        catch (Exception ex) { ReportStatus.Text = "Не удалось скопировать путь: " + ex.Message; ReportStatus.Foreground = Res("Brush.Danger"); }
    }
}
