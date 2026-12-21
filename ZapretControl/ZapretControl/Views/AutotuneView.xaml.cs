using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ZapretControl.Services;

namespace ZapretControl.Views;

public partial class AutotuneView : UserControl
{
    private readonly AppHost _host;
    private readonly ObservableCollection<ProbeTarget> _targets;
    private readonly ObservableCollection<CandidateResult> _rows = new();
    private readonly Dictionary<string, int> _indexByKey = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private bool _ready;
    private bool _running;
    private AutotuneReport? _lastReport;
    private AutotuneDepth _depth = AutotuneDepth.Standard;

    public event Action? StrategiesRequested;
    public event Action<AutotuneReport>? Finished;
    public bool IsRunning => _running;

    public AutotuneView(AppHost host)
    {
        InitializeComponent();
        _host = host;
        _targets = new ObservableCollection<ProbeTarget>(host.Bypass.Settings.Targets);
        TargetsList.ItemsSource = _targets;
        ResultsList.ItemsSource = _rows;
        _depth = host.Bypass.Settings.AutotuneDepth;
        DepthExpress.IsChecked = _depth == AutotuneDepth.Express;
        DepthStandard.IsChecked = _depth == AutotuneDepth.Standard;
        DepthThorough.IsChecked = _depth == AutotuneDepth.Thorough;
        VariantsToggle.IsChecked = host.Bypass.Settings.AutotuneGenerateVariants;
        EnginesToggle.IsChecked = host.Bypass.Settings.AutotuneBothEngines;
        _ready = true;
        UpdateDepthHint();
        UpdateHeader();
        AccentTheme.Changed += () =>
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(() => { if (!_running && _lastReport is not null) ApplyCompleted(_lastReport); }));
        };
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    private static Geometry Geo(string key) => (Geometry)Application.Current.FindResource(key);

    public Task OnShownAsync()
    {
        UpdateHeader();
        return Task.CompletedTask;
    }

    private void UpdateHeader()
    {
        var engines = _host.Bypass.Engines.Where(e => e.IsAvailable).ToList();
        HeaderCountText.Text = $"{engines.Count} {(engines.Count == 1 ? "ядро" : "ядра")} · {engines.Sum(e => e.StrategyCount)} профилей";
    }

    private void UpdateDepthHint()
    {
        var o = AutotuneDepthOptions.For(_depth);
        DepthHintText.Text = $"{o.Hint} · до {o.MaxVariantsRound1 + (o.MaxRounds > 1 ? o.MaxVariantsRound2 : 0)} вариантов";
    }

    private void Depth_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _depth = Enum.TryParse<AutotuneDepth>((sender as FrameworkElement)?.Tag as string, true, out var d) ? d : AutotuneDepth.Standard;
        _host.Bypass.Settings.AutotuneDepth = _depth;
        _host.Store.Save(_host.Bypass.Settings);
        UpdateDepthHint();
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _host.Bypass.Settings.AutotuneGenerateVariants = VariantsToggle.IsChecked == true;
        _host.Bypass.Settings.AutotuneBothEngines = EnginesToggle.IsChecked == true;
        _host.Store.Save(_host.Bypass.Settings);
    }

    private void ConfigMessage(string text, bool error)
    {
        ConfigFeedback.Text = text;
        ConfigFeedback.Foreground = Res(error ? "Brush.Danger" : "Brush.Muted");
        ConfigFeedback.Visibility = Visibility.Visible;
    }

    private void CustomTargetBox_TextChanged(object sender, TextChangedEventArgs e)
        => CustomTargetPlaceholder.Visibility = string.IsNullOrEmpty(CustomTargetBox.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void AddTarget_Click(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        string text = CustomTargetBox.Text.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
        {
            ConfigMessage("Введите полный адрес, например https://example.com", true);
            return;
        }
        if (_targets.Any(t => t.Url.Equals(uri.ToString(), StringComparison.OrdinalIgnoreCase) || t.Url.TrimEnd('/').Equals(text.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)))
        {
            ConfigMessage("Такой адрес уже есть в списке.", true);
            return;
        }
        _targets.Add(new ProbeTarget { Id = "custom-" + Guid.NewGuid().ToString("N")[..8], Title = uri.Host, Url = uri.GetLeftPart(UriPartial.Authority), Group = "Свои", Weight = 1, IsCustom = true, IsEnabled = true });
        _host.Bypass.Settings.Targets = _targets.ToList();
        _host.Store.Save(_host.Bypass.Settings);
        CustomTargetBox.Clear();
        ConfigMessage("Цель добавлена с весом ×1.", false);
    }

    private void RemoveTarget_Click(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        if ((sender as FrameworkElement)?.Tag is ProbeTarget t && t.IsCustom)
        {
            _targets.Remove(t);
            _host.Bypass.Settings.Targets = _targets.ToList();
            _host.Store.Save(_host.Bypass.Settings);
            ConfigFeedback.Visibility = Visibility.Collapsed;
        }
    }

    private async void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        ConfigFeedback.Visibility = Visibility.Collapsed;
        var targets = _targets.Where(t => t.IsEnabled).ToList();
        if (targets.Count == 0) { ConfigMessage("Включите хотя бы одну цель проверки.", true); return; }
        if (targets.Any(t => !Uri.TryCreate(t.Url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")))
        { ConfigMessage("Среди целей есть адрес с ошибкой. Исправьте или удалите его.", true); return; }
        bool both = EnginesToggle.IsChecked == true;
        var available = _host.Bypass.Engines.Where(e => e.IsAvailable).Select(e => e.Id).ToList();
        var ids = both ? available : new List<string> { _host.Bypass.Settings.ActiveEngineId };
        ids = ids.Where(id => available.Contains(id, StringComparer.OrdinalIgnoreCase)).Distinct().ToList();
        if (ids.Count == 0) ids = available;
        if (ids.Count == 0) { ConfigMessage("Ядра обхода не найдены. Перезапустите приложение.", true); return; }

        var settings = _host.Bypass.Settings;
        settings.Targets = _targets.ToList();
        settings.AutotuneDepth = _depth;
        settings.AutotuneGenerateVariants = VariantsToggle.IsChecked == true;
        settings.AutotuneBothEngines = both;
        _host.Store.Save(settings);
        var options = AutotuneDepthOptions.For(_depth);
        var request = new AutotuneRequest
        {
            EngineIds = ids, Targets = targets.Select(CloneTarget).ToList(), Depth = _depth,
            GenerateVariants = settings.AutotuneGenerateVariants,
            TimeoutMs = _depth == AutotuneDepth.Express ? 2600 : _depth == AutotuneDepth.Thorough ? 3500 : 3000,
            BudgetSeconds = _depth == AutotuneDepth.Express ? 240 : _depth == AutotuneDepth.Thorough ? 720 : 480,
        };
        _running = true;
        _lastReport = null;
        _rows.Clear(); _indexByKey.Clear();
        _cts?.Dispose(); _cts = new CancellationTokenSource();
        SetRunningUi(true);
        StageTitle.Text = "Подготовка";
        StageDetail.Text = "Останавливаю службу и освобождаю драйвер…";
        ProgressPercentText.Text = "0%"; StageProgress.Value = 0;
        LastLogText.Text = "";
        ResultsSummaryText.Text = "Запуск…";
        try
        {
            var progress = new Progress<AutotuneUpdate>(OnUpdate);
            var report = await _host.Autotune.RunAsync(request, progress, _cts.Token);
            _running = false;
            _lastReport = report;
            SetRunningUi(false);
            ApplyCompleted(report);
            Finished?.Invoke(report);
        }
        catch (Exception ex)
        {
            _running = false;
            _host.Log.Error("ПОДБОР", "Непредвиденная ошибка интерфейса подбора: " + ex.Message);
            SetRunningUi(false);
            _lastReport = new AutotuneReport { Success = false, Message = ex.Message, Finished = DateTime.Now };
            ApplyCompleted(_lastReport);
        }
        finally
        {
            _cts?.Dispose(); _cts = null;
        }
    }

    private static ProbeTarget CloneTarget(ProbeTarget t) => new() { Id = t.Id, Title = t.Title, Url = t.Url, Group = t.Group, Weight = t.Weight, IsCustom = t.IsCustom, IsEnabled = t.IsEnabled };

    private void OnUpdate(AutotuneUpdate u)
    {
        switch (u.Kind)
        {
            case AutotuneUpdateKind.Log:
                if (!string.IsNullOrWhiteSpace(u.Message))
                {
                    LastLogText.Text = u.Message.Trim();
                    LastLogText.Foreground = Res(u.Level switch { "error" => "Brush.Danger", "warn" => "Brush.Warn", "success" => "Brush.Ok", _ => "Brush.Dim" });
                }
                break;
            case AutotuneUpdateKind.Progress:
                if (!string.IsNullOrEmpty(u.Stage)) StageTitle.Text = u.Stage;
                if (!string.IsNullOrEmpty(u.Detail)) StageDetail.Text = u.Detail;
                StageProgress.Value = u.Percent;
                ProgressPercentText.Text = $"{u.Percent:0}%";
                ProgressCounterText.Text = u.Total > 0 ? $"{u.Current} из {u.Total} шагов" : "";
                ResultsEmptyPanel.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                break;
            case AutotuneUpdateKind.Candidate:
                if (u.Candidate is null) break;
                ResultsEmptyPanel.Visibility = Visibility.Collapsed;
                if (_indexByKey.TryGetValue(u.Candidate.Key, out int idx) && idx < _rows.Count) _rows[idx] = u.Candidate;
                else { _indexByKey[u.Candidate.Key] = _rows.Count; _rows.Add(u.Candidate); }
                UpdateSummary();
                break;
            case AutotuneUpdateKind.Completed:
                if (!string.IsNullOrEmpty(u.Stage)) StageTitle.Text = u.Stage;
                StageProgress.Value = 100; ProgressPercentText.Text = "100%";
                break;
        }
    }

    private void UpdateSummary()
    {
        int tested = _rows.Count(r => r.Status is "Отсев" or "Финалист" or "Вариант");
        var best = _rows.Where(r => r.Status is "Отсев" or "Финалист" or "Вариант").OrderByDescending(r => r.MedianScore > 0 ? r.MedianScore : r.Score).ThenBy(r => r.LatencyMs).FirstOrDefault();
        ResultsSummaryText.Text = best is null ? "Запуск…" : $"{tested} проверено · лидер {best.PrimaryScoreText}";
    }

    private void SetRunningUi(bool running)
    {
        ConfigContent.IsEnabled = !running;
        BtnStart.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        BtnCancel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        BtnCancel.IsEnabled = true;
        StageProgress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        ProgressPercentText.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        ProgressInfoRow.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        StageDot.Fill = Res(running ? "Brush.Accent" : "Brush.Muted");
        if (running)
        {
            WinnerPanel.Visibility = Visibility.Collapsed;
            ResultsEmptyPanel.Visibility = Visibility.Visible;
        }
    }

    private void ApplyCompleted(AutotuneReport report)
    {
        var sorted = _rows.OrderByDescending(r => r.MedianScore > 0 ? r.MedianScore : r.Score).ThenBy(r => r.LaunchFailed ? 1 : 0).ThenBy(r => r.LatencyMs).ToList();
        _rows.Clear(); _indexByKey.Clear();
        foreach (var r in sorted) { _indexByKey[r.Key] = _rows.Count; _rows.Add(r); }
        ResultsEmptyPanel.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSummary();
        ProgressPercentText.Text = "100%"; StageProgress.Value = 100;
        WinnerPanel.Visibility = Visibility.Visible;
        WinnerButton.Visibility = Visibility.Collapsed;
        if (report.Success && report.Winner is not null)
        {
            StageDot.Fill = Res("Brush.Ok"); StageTitle.Text = "Готово";
            LastLogText.Text = report.Message; LastLogText.Foreground = Res("Brush.Ok");
            WinnerPanel.Background = Res("Brush.AccentSoft"); WinnerPanel.BorderBrush = Res("Brush.AccentBorder");
            WinnerIconTile.Background = Res("Brush.SurfaceDeep"); WinnerIcon.Stroke = Res("Brush.Accent"); WinnerIcon.Data = Geo("Icon.Bolt");
            WinnerTitle.Text = $"Победитель · {report.Winner.DisplayName}";
            string extra = report.Winner.IsCustom ? "сохранена как MY-BEST · " : "";
            WinnerSubtitle.Text = $"{report.Winner.EngineName} {report.Winner.EngineVersion} · {extra}запущена автоматической службой · вариантов собрано: {report.VariantsBuilt}";
            WinnerButton.Visibility = Visibility.Visible;
            ResultsSummaryText.Text = $"{report.Results.Count} стратегий проверено · победитель {report.Winner.DisplayName}";
        }
        else if (report.Cancelled)
        {
            StageDot.Fill = Res("Brush.Warn"); StageTitle.Text = "Отменено";
            LastLogText.Text = report.Message; LastLogText.Foreground = Res("Brush.Warn");
            WinnerPanel.Background = Res("Brush.WarnSoft"); WinnerPanel.BorderBrush = new SolidColorBrush(Color.FromRgb(86, 67, 42));
            WinnerIconTile.Background = new SolidColorBrush(Color.FromRgb(56, 43, 29)); WinnerIcon.Stroke = Res("Brush.Warn"); WinnerIcon.Data = Geo("Icon.Stop");
            WinnerTitle.Text = "Подбор отменён"; WinnerSubtitle.Text = report.Message;
        }
        else
        {
            StageDot.Fill = Res("Brush.Danger"); StageTitle.Text = report.Winner is null && _rows.Count == 0 ? "Не запущено" : "Есть проблема";
            LastLogText.Text = report.Message; LastLogText.Foreground = Res("Brush.Danger");
            WinnerPanel.Background = Res("Brush.DangerSoft"); WinnerPanel.BorderBrush = new SolidColorBrush(Color.FromRgb(99, 45, 58));
            WinnerIconTile.Background = new SolidColorBrush(Color.FromRgb(66, 31, 40)); WinnerIcon.Stroke = Res("Brush.Danger"); WinnerIcon.Data = Geo("Icon.Alert");
            WinnerTitle.Text = "Подбор не завершён"; WinnerSubtitle.Text = report.Message;
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        if (!_running) return;
        BtnCancel.IsEnabled = false;
        StageDetail.Text = "Останавливаю подбор и возвращаю прежнюю стратегию…";
        _cts?.Cancel();
    }

    public void RequestCancel()
    {
        if (_running) _cts?.Cancel();
    }

    public async Task WaitForIdleAsync(int timeoutMs = 12000)
    {
        var sw = Stopwatch.StartNew();
        while (_running && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(120);
    }

    private void WinnerButton_Click(object sender, RoutedEventArgs e) => StrategiesRequested?.Invoke();
}
