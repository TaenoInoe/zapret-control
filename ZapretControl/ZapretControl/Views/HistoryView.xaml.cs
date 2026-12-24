using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ZapretControl.Services;

namespace ZapretControl.Views;

public partial class HistoryView : UserControl
{
    private readonly AppHost _host;
    private int _hours = 168;
    private bool _ready;
    private DateTime _lastRefreshUtc = DateTime.MinValue;
    private List<QualitySample> _visible = new();
    private List<EventRow> _allEvents = new();
    private bool _eventsExpanded;
    private readonly List<(double Center, DateTime Utc, int Count, double Avail, double Latency)> _bars = new();

    public HistoryView(AppHost host)
    {
        InitializeComponent();
        _host = host;
        var s = host.Bypass.Settings;
        HistoryToggle.IsChecked = s.QualityHistoryEnabled;
        UpdateIntervalUi();
        _ready = true;
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    public async Task OnShownAsync() { await Task.Yield(); _eventsExpanded = false; Refresh(); }

    public void RefreshLive()
    {
        if (!_ready || DateTime.UtcNow - _lastRefreshUtc < TimeSpan.FromSeconds(15)) return;
        Refresh();
    }

    private sealed class StrategyRow
    {
        public string Strategy { get; set; } = ""; public string SamplesText { get; set; } = "";
        public string Availability { get; set; } = ""; public Brush AvailabilityBrush { get; set; } = Brushes.Gray;
        public string Latency { get; set; } = "";
    }
    private sealed class EventRow { public string When { get; set; } = ""; public string Text { get; set; } = ""; public Brush KindBrush { get; set; } = Brushes.Gray; }

    private void Refresh()
    {
        _lastRefreshUtc = DateTime.UtcNow;
        var since = DateTime.UtcNow.AddHours(-_hours);
        _visible = _host.History.LoadSamples(since);
        SamplesCountText.Text = _visible.Count.ToString();
        var valid = _visible.Where(s => s.MaxScore > 0).ToList();
        AvailabilityAvgText.Text = valid.Count > 0 ? valid.Average(s => s.AvailabilityPercent).ToString("0.#") + "%" : "—";
        var lat = valid.Where(s => s.Reachable > 0 && s.BypassRunning && s.LatencyMs > 0).ToList();
        LatencyAvgText.Text = lat.Count > 0 ? lat.Average(s => s.LatencyMs).ToString("0") + " мс" : "—";
        LastSampleText.Text = _visible.Count > 0 ? _visible.Max(s => s.TimestampUtc).ToLocalTime().ToString("HH:mm") : "—";
        var rows = ConnectionHistoryService.SummarizeByStrategy(_visible).Select(x => new StrategyRow
        {
            Strategy = x.Strategy, SamplesText = $"{x.Samples} зам. · последний {x.LastUtc?.ToLocalTime():dd.MM HH:mm}",
            Availability = x.AverageAvailabilityPercent.ToString("0.#") + "%", AvailabilityBrush = Res(x.AverageAvailabilityPercent >= 80 ? "Brush.Ok" : x.AverageAvailabilityPercent >= 55 ? "Brush.Warn" : "Brush.Danger"),
            Latency = x.AverageLatencyMs > 0 ? x.AverageLatencyMs.ToString("0") + " мс" : "—",
        }).ToList();
        StrategyList.ItemsSource = rows; StrategiesEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var events = _host.History.LoadEvents(since).TakeLast(30).Reverse().Select(e => new EventRow
        {
            When = e.TimestampUtc.ToLocalTime().ToString("dd.MM HH:mm:ss") + " · " + e.Kind, Text = e.Text,
            KindBrush = Res(e.Kind == "telegram" ? "Brush.Warn" : e.Kind == "network" ? "Brush.Accent" : "Brush.Ok"),
        }).ToList();
        _allEvents = events;
        ApplyEventsVisibility();
        HistoryEmptyText.Visibility = _visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DrawChart();
    }

    private void ApplyEventsVisibility()
    {
        EventsList.ItemsSource = _eventsExpanded ? _allEvents : _allEvents.Take(2).ToList();
        EventsEmptyText.Visibility = _allEvents.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnEventsToggle.Visibility = _allEvents.Count > 2 ? Visibility.Visible : Visibility.Collapsed;
        BtnEventsToggleText.Text = Localizer.T(_eventsExpanded ? "events.collapse" : "events.showAll", _allEvents.Count);
        BtnEventsToggle.ToolTip = Localizer.T(_eventsExpanded ? "events.collapseTip" : "events.showTip");
    }

    private void BtnEventsToggle_Click(object sender, RoutedEventArgs e)
    {
        _eventsExpanded = !_eventsExpanded;
        ApplyEventsVisibility();
    }

    private void DrawChart()
    {
        HistoryCanvas.Children.Clear(); _bars.Clear();
        double w = HistoryCanvas.ActualWidth, h = HistoryCanvas.ActualHeight;
        if (w < 100 || h < 80) return;
        double left = 36, top = 12, bottom = 24, right = 14, plotW = w - left - right, plotH = h - top - bottom;
        var grid = new SolidColorBrush(Color.FromArgb(52, 130, 170, 190));
        var dim = Res("Brush.Muted");
        for (int i = 0; i <= 4; i++)
        {
            double y = top + plotH * i / 4.0;
            HistoryCanvas.Children.Add(new Line { X1 = left, X2 = w - right, Y1 = y, Y2 = y, Stroke = grid, StrokeThickness = 1 });
            var label = new TextBlock { Text = (100 - i * 25) + "%", FontSize = 9.5, Foreground = dim };
            Canvas.SetLeft(label, 1); Canvas.SetTop(label, y - 7); HistoryCanvas.Children.Add(label);
        }
        if (_visible.Count == 0) return;
        var now = DateTime.UtcNow; var since = now.AddHours(-_hours); var span = (now - since).TotalSeconds;
        int buckets = Math.Clamp((int)(plotW / 22), 12, 48);
        var sums = new double[buckets]; var cnt = new int[buckets]; var latSum = new double[buckets]; var latCnt = new int[buckets]; var starts = new DateTime[buckets];
        for (int i = 0; i < buckets; i++) starts[i] = since.AddSeconds(span * i / buckets);
        foreach (var s in _visible)
        {
            int i = Math.Clamp((int)((s.TimestampUtc - since).TotalSeconds / span * buckets), 0, buckets - 1);
            sums[i] += s.AvailabilityPercent; cnt[i]++; if (s.Reachable > 0 && s.BypassRunning && s.LatencyMs > 0) { latSum[i] += s.LatencyMs; latCnt[i]++; }
        }
        double maxLat = 200; for (int i = 0; i < buckets; i++) if (latCnt[i] > 0) maxLat = Math.Max(maxLat, latSum[i] / latCnt[i]);
        double slot = plotW / buckets;
        var accent = ((SolidColorBrush)Res("Brush.Accent")).Color;
        var warn = ((SolidColorBrush)Res("Brush.Warn")).Color;
        var points = new PointCollection();
        for (int i = 0; i < buckets; i++)
        {
            if (cnt[i] == 0) continue;
            double cx = left + slot * (i + 0.5), avail = sums[i] / cnt[i], latAvg = latCnt[i] > 0 ? latSum[i] / latCnt[i] : 0;
            double barW = Math.Min(24, slot * 0.62), barH = plotH * avail / 100.0;
            var c = avail >= 80 ? accent : avail >= 55 ? warn : Color.FromRgb(255, 112, 112);
            var rect = new Rectangle { Width = barW, Height = Math.Max(1, barH), RadiusX = 3, RadiusY = 3, Fill = new SolidColorBrush(Color.FromArgb(145, c.R, c.G, c.B)), Stroke = new SolidColorBrush(c), StrokeThickness = 0.8 };
            Canvas.SetLeft(rect, cx - barW / 2); Canvas.SetTop(rect, top + plotH - barH); HistoryCanvas.Children.Add(rect);
            _bars.Add((cx, starts[i], cnt[i], avail, latAvg));
            if (latCnt[i] > 0) points.Add(new Point(cx, top + plotH * (1 - latAvg / maxLat)));
        }
        if (points.Count >= 2)
        {
            var line = new Polyline { Points = points, Stroke = Res("Brush.Warn"), StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round };
            HistoryCanvas.Children.Add(line);
        }
        foreach (var p in points) { var dot = new Ellipse { Width = 5, Height = 5, Fill = Res("Brush.Warn") }; Canvas.SetLeft(dot, p.X - 2.5); Canvas.SetTop(dot, p.Y - 2.5); HistoryCanvas.Children.Add(dot); }
        for (int i = 0; i <= 4; i++)
        {
            var t = new TextBlock { Text = since.AddSeconds(span * i / 4).ToLocalTime().ToString(_hours <= 24 ? "HH:mm" : "dd.MM"), FontSize = 9.5, Foreground = dim };
            double x = left + plotW * i / 4.0; Canvas.SetLeft(t, Math.Clamp(x - 16, left - 12, w - 35)); Canvas.SetTop(t, top + plotH + 6); HistoryCanvas.Children.Add(t);
        }
        var legend = new TextBlock { Text = $"Шкала задержки: 0…{maxLat:0} мс", FontSize = 9.5, Foreground = dim }; Canvas.SetLeft(legend, left + 4); Canvas.SetTop(legend, top + 2); HistoryCanvas.Children.Add(legend);
        ChartHintText.Text = "Столбики — взвешенная доступность проверенных целей. Янтарная линия — средняя задержка успешных ответов по шкале справа/вверху. Наведите на столбик для подробностей.";
    }

    private void HistoryCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawChart();
    private void HistoryCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_bars.Count == 0) return; double x = e.GetPosition(HistoryCanvas).X;
        var nearest = _bars.OrderBy(b => Math.Abs(b.Center - x)).First();
        if (Math.Abs(nearest.Center - x) > 22) { ChartTooltipText.Text = ""; return; }
        ChartTooltipText.Text = $"{nearest.Utc.ToLocalTime():dd.MM.yyyy HH:mm} · замеров: {nearest.Count} · доступность {nearest.Avail:0.#}% · задержка {(nearest.Latency > 0 ? nearest.Latency.ToString("0") + " мс" : "—")}";
    }
    private void HistoryCanvas_MouseLeave(object sender, MouseEventArgs e) => ChartTooltipText.Text = "";

    private void HistoryToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        bool on = HistoryToggle.IsChecked == true; var s = _host.Bypass.Settings; s.QualityHistoryEnabled = on; _host.Store.Save(s);
        _host.Log.Info("ИСТОРИЯ", on ? "Локальная история качества включена." : "Локальная история качества выключена; сохранённые замеры не удалялись.");
        HistoryFeedback.Text = on ? "Готово: новые замеры будут записываться локально с выбранным интервалом." : "Запись остановлена. Уже сохранённые данные остались и доступны; очистить их можно кнопкой ниже.";
        HistoryFeedback.Foreground = Res(on ? "Brush.Ok" : "Brush.Muted"); HistoryFeedback.Visibility = Visibility.Visible;
    }

    private void Interval_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string raw } || !int.TryParse(raw, out int minutes)) return;
        var s = _host.Bypass.Settings; s.QualityHistoryIntervalMinutes = Math.Clamp(minutes, 1, 60); _host.Store.Save(s); UpdateIntervalUi();
        HistoryFeedback.Text = $"Интервал изменён: каждые {s.QualityHistoryIntervalMinutes} мин, пока приложение открыто или в трее."; HistoryFeedback.Foreground = Res("Brush.Ok"); HistoryFeedback.Visibility = Visibility.Visible;
    }
    private void UpdateIntervalUi() { int m = Math.Clamp(_host.Bypass.Settings.QualityHistoryIntervalMinutes, 1, 60); IntervalText.Text = $"Сейчас: каждые {m} минут, пока приложение открыто или в трее."; }

    private void Range_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string raw } || !int.TryParse(raw, out int hours)) return;
        _hours = hours; Range24.Style = (Style)FindResource(hours == 24 ? "Button.Secondary" : "Button.Ghost"); Range7.Style = (Style)FindResource(hours == 168 ? "Button.Secondary" : "Button.Ghost"); Range30.Style = (Style)FindResource(hours == 720 ? "Button.Secondary" : "Button.Ghost"); Refresh();
    }
    private void BtnRefresh_Click(object sender, RoutedEventArgs e) { Refresh(); HistoryFeedback.Text = "История перечитана с диска."; HistoryFeedback.Foreground = Res("Brush.Muted"); HistoryFeedback.Visibility = Visibility.Visible; }
    private void BtnClear_Click(object sender, RoutedEventArgs e)
    {
        if (UiTranslator.MsgBox("Очистить всю локальную историю качества и событий автоматики?\n\nФайлы истории будут удалены без возможности восстановления. Настройки, обход, списки и Telegram-прокси не изменятся.", "История соединения", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { _host.History.Clear(); _host.Log.Info("ИСТОРИЯ", "Локальная история качества очищена пользователем."); HistoryFeedback.Text = "История очищена. Новые замеры начнут накапливаться снова, если запись включена."; HistoryFeedback.Foreground = Res("Brush.Ok"); HistoryFeedback.Visibility = Visibility.Visible; Refresh(); }
        catch (Exception ex) { HistoryFeedback.Text = "Не удалось очистить историю: " + ex.Message; HistoryFeedback.Foreground = Res("Brush.Danger"); HistoryFeedback.Visibility = Visibility.Visible; }
    }
}
