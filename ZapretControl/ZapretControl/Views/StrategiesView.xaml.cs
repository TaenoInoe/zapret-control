using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ZapretControl.Services;

namespace ZapretControl.Views;

public partial class StrategiesView : UserControl
{
    private readonly AppHost _host;
    private readonly ObservableCollection<StrategyDescriptor> _rows = new();
    private List<StrategyDescriptor> _all = new();
    private StrategyDescriptor? _selected;
    private string _engineFilter = "all";
    private bool _ready;
    private bool _busy;

    public StrategiesView(AppHost host)
    {
        InitializeComponent();
        _host = host;
        StrategyList.ItemsSource = _rows;
        _ready = true;
        AccentTheme.Changed += () => { if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(() => RefreshList(_selected?.Key))); };
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    private static Geometry Geo(string key) => (Geometry)Application.Current.FindResource(key);

    public Task OnShownAsync()
    {
        RefreshList(_selected?.Key);
        return Task.CompletedTask;
    }

    public void RefreshList(string? selectKey = null)
    {
        string? keep = selectKey ?? _selected?.Key;
        _all = _host.Bypass.ScanStrategies();
        ApplyFilter(keep);
    }

    private void ApplyFilter(string? keepKey)
    {
        if (!_ready) return;
        string query = SearchBox.Text.Trim();
        IEnumerable<StrategyDescriptor> q = _all;
        if (_engineFilter == "modern") q = q.Where(s => s.Kind == EngineKind.Modern);
        else if (_engineFilter == "classic") q = q.Where(s => s.Kind == EngineKind.Classic);
        if (query.Length > 0)
            q = q.Where(s => s.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) || s.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)
                          || s.Category.Contains(query, StringComparison.OrdinalIgnoreCase) || s.EngineName.Contains(query, StringComparison.OrdinalIgnoreCase));
        var filtered = q.ToList();
        _rows.Clear();
        foreach (var s in filtered) _rows.Add(s);
        CountText.Text = $"{filtered.Count} из {_all.Count} стратегий";
        EmptyList.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StrategyList.Visibility = filtered.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var chosen = filtered.FirstOrDefault(s => s.Key.Equals(keepKey, StringComparison.OrdinalIgnoreCase))
                     ?? filtered.FirstOrDefault(s => s.IsActive)
                     ?? filtered.FirstOrDefault();
        if (chosen is not null && !ReferenceEquals(StrategyList.SelectedItem, chosen))
            StrategyList.SelectedItem = chosen;
        _selected = chosen;
        StrategyList.ScrollIntoView(chosen);
        ShowDetails();
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _engineFilter = (sender as FrameworkElement)?.Tag as string ?? "all";
        ApplyFilter(_selected?.Key);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilter(_selected?.Key);
    }

    private void StrategyList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (StrategyList.SelectedItem is StrategyDescriptor s) { _selected = s; ShowDetails(); }
    }

    private void ShowDetails()
    {
        var s = _selected;
        DetailPanel.Visibility = s is null ? Visibility.Collapsed : Visibility.Visible;
        NoSelection.Visibility = s is null ? Visibility.Visible : Visibility.Collapsed;
        if (s is null) return;
        DetailName.Text = s.DisplayName;
        DetailFile.Text = $"{s.FileName}   ·   {s.EngineName} {s.EngineVersion}";
        DetailDescription.Text = s.Description;
        DetailTags.ItemsSource = s.Tags;
        StatProfiles.Text = s.ProfileCount.ToString();
        StatCategory.Text = s.Category;
        StatEngine.Text = s.EngineVersion;
        DetailPath.Text = "Расположение:  " + s.FilePath;
        var st = _host.Bypass.GetStatus();
        if (s.IsActive && st.Running)
        {
            DetailBadge.Background = Res("Brush.AccentSoft"); DetailBadge.BorderBrush = Res("Brush.AccentBorder");
            DetailBadgeText.Foreground = Res("Brush.Accent"); DetailBadgeText.Text = "АКТИВНА СЕЙЧАС · ОБХОД РАБОТАЕТ";
            BtnActivate.Style = (Style)FindResource("Button.Secondary");
            BtnActivateText.Text = "Перезапустить обход"; ActivateIcon.Data = Geo("Icon.Refresh");
            BtnStop.Visibility = Visibility.Visible;
        }
        else if (s.IsActive)
        {
            DetailBadge.Background = Res("Brush.WarnSoft"); DetailBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(84, 65, 38));
            DetailBadgeText.Foreground = Res("Brush.Warn"); DetailBadgeText.Text = "ВЫБРАНА · ОБХОД СЕЙЧАС ОСТАНОВЛЕН";
            BtnActivate.Style = (Style)FindResource("Button.Primary");
            BtnActivateText.Text = "Запустить обход"; ActivateIcon.Data = Geo("Icon.Play");
            BtnStop.Visibility = Visibility.Collapsed;
        }
        else
        {
            DetailBadge.Background = Res("Brush.SurfaceAlt"); DetailBadge.BorderBrush = Res("Brush.Border");
            DetailBadgeText.Foreground = Res("Brush.Muted"); DetailBadgeText.Text = "НЕ АКТИВНА";
            BtnActivate.Style = (Style)FindResource("Button.Primary");
            BtnActivateText.Text = "Сделать активной и запустить"; ActivateIcon.Data = Geo("Icon.Play");
            BtnStop.Visibility = Visibility.Collapsed;
        }
        BtnActivate.IsEnabled = !_busy;
        BtnStop.IsEnabled = !_busy && st.Running;
    }

    private void Feedback(string text, string key)
    {
        DetailFeedback.Text = text; DetailFeedback.Foreground = Res(key); DetailFeedback.Visibility = Visibility.Visible;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BtnActivate.IsEnabled = !busy;
        BtnStop.IsEnabled = !busy;
        StrategyList.IsEnabled = !busy;
    }

    private async void BtnActivate_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _selected is null) return;
        var s = _selected; var key = s.Key;
        SetBusy(true); DetailFeedback.Visibility = Visibility.Collapsed;
        BtnActivateText.Text = s.IsActive && _host.Bypass.GetStatus().Running ? "Перезапускаю…" : "Запускаю…";
        try
        {
            var st = _host.Bypass.GetStatus();
            OperationResult r = s.IsActive && st.Running ? await _host.Bypass.RestartAsync() : await _host.Bypass.StartAsync(s, true, _host.Bypass.Settings.ServiceAutoStart);
            SetBusy(false);
            RefreshList(key);
            Feedback(r.Ok ? "Готово. Стратегия работает как служба Windows." : r.Message, r.Ok ? "Brush.Ok" : "Brush.Danger");
        }
        catch (Exception ex)
        {
            _host.Log.Error("СТРАТЕГИИ", "Ошибка применения: " + ex.Message);
            SetBusy(false); RefreshList(key); Feedback("Ошибка: " + ex.Message, "Brush.Danger");
        }
    }

    private async void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        string? key = _selected?.Key;
        SetBusy(true); DetailFeedback.Visibility = Visibility.Collapsed;
        try
        {
            var r = await _host.Bypass.StopAsync();
            SetBusy(false); RefreshList(key);
            Feedback(r.Ok ? "Обход остановлен." : r.Message, r.Ok ? "Brush.Ok" : "Brush.Danger");
        }
        catch (Exception ex) { SetBusy(false); Feedback("Ошибка: " + ex.Message, "Brush.Danger"); }
    }
}
