using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ZapretControl.Services;

namespace ZapretControl.Views;

public partial class ListsView : UserControl
{
    private readonly AppHost _host;
    private readonly ObservableCollection<ListFileRow> _rows = new();
    private List<string> _allEntries = new();
    private List<string> _visibleEntries = new();
    private ListFileInfo? _selected;
    private string _engineId = "classic-1.9.9d";
    private bool _ready;
    private bool _busy;
    private bool _suppressSelection;
    private int _loadVersion;

    public ListsView(AppHost host)
    {
        InitializeComponent();
        _host = host;
        FilesList.ItemsSource = _rows;
        var available = host.Bypass.Engines.Where(e => e.IsAvailable).Select(e => e.Id).ToList();
        _engineId = available.Contains(host.Bypass.Settings.ActiveEngineId, StringComparer.OrdinalIgnoreCase)
            ? host.Bypass.Settings.ActiveEngineId : available.FirstOrDefault() ?? _engineId;
        EngineModern.IsChecked = _engineId == "modern-2.0.0";
        EngineClassic.IsChecked = _engineId == "classic-1.9.9d";
        _ready = true;
        AccentTheme.Changed += () =>
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(() => { if (IsVisible && !_busy) _ = RefreshAsync(_selected?.FileName); }));
        };
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    public async Task OnShownAsync() => await RefreshAsync(_selected?.FileName);

    private void Engine_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if ((sender as FrameworkElement)?.Tag is not string id || id == _engineId) return;
        _engineId = id;
        _selected = null;
        HideFeedback();
        _ = RefreshAsync(null);
    }

    private async Task RefreshAsync(string? keepFile, bool preserveSearch = false)
    {
        int version = ++_loadVersion;
        var engines = _host.Bypass.Engines.Where(e => e.IsAvailable).ToList();
        var engine = engines.FirstOrDefault(e => e.Id.Equals(_engineId, StringComparison.OrdinalIgnoreCase)) ?? engines.FirstOrDefault();
        if (engine is null) { HeaderCountText.Text = "Ядра не найдены"; NoFilesPanel.Visibility = Visibility.Visible; return; }
        _engineId = engine.Id;
        var catalog = await Task.Run(() => _host.Lists.GetCatalog(new[] { engine }));
        if (version != _loadVersion) return;
        string previousSearch = preserveSearch && _selected is not null && string.Equals(_selected.FileName, keepFile, StringComparison.OrdinalIgnoreCase)
            ? SearchEntriesBox.Text : "";
        _suppressSelection = true;
        _rows.Clear();
        foreach (var info in catalog)
        {
            bool ip = info.Kind == "ip";
            _rows.Add(new ListFileRow
            {
                Info = info,
                TileBrush = Res(info.IsUserList ? "Brush.AccentSoft" : ip ? "Brush.InfoSoft" : "Brush.SurfaceAlt"),
                IconBrush = Res(info.IsUserList ? "Brush.Accent" : ip ? "Brush.Info" : "Brush.Muted"),
            });
        }
        HeaderCountText.Text = $"{engine.Name} {engine.Version} · {_rows.Count} {RussianPlural(_rows.Count, "файл", "файла", "файлов")}";
        NoFilesPanel.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FilesList.Visibility = _rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var chosen = _rows.FirstOrDefault(r => r.FileName.Equals(keepFile, StringComparison.OrdinalIgnoreCase))
                     ?? _rows.FirstOrDefault(r => r.Info.Recommended) ?? _rows.FirstOrDefault();
        FilesList.SelectedItem = chosen;
        _suppressSelection = false;
        _selected = chosen?.Info;
        if (_selected is null)
        {
            EditorPanel.Visibility = Visibility.Collapsed;
            NoFilePanel.Visibility = Visibility.Visible;
            return;
        }
        EditorPanel.Visibility = Visibility.Visible;
        NoFilePanel.Visibility = Visibility.Collapsed;
        await LoadSelectedAsync(previousSearch);
    }

    private async Task LoadSelectedAsync(string? searchText = null)
    {
        var info = _selected;
        if (info is null) return;
        int version = ++_loadVersion;
        var entries = await Task.Run(() => _host.Lists.ReadEntries(info));
        if (version != _loadVersion || _selected is null || !_selected.FullPath.Equals(info.FullPath, StringComparison.OrdinalIgnoreCase)) return;
        _allEntries = entries;
        UpdateDetailsHeader(info);
        EntryInput.Clear();
        EntryPlaceholder.Visibility = Visibility.Visible;
        string targetSearch = searchText ?? "";
        if (!SearchEntriesBox.Text.Equals(targetSearch, StringComparison.Ordinal)) SearchEntriesBox.Text = targetSearch;
        SearchPlaceholder.Visibility = targetSearch.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilter();
    }

    private void UpdateDetailsHeader(ListFileInfo info)
    {
        SelectedFileTitle.Text = info.Title;
        SelectedFileSub.Text = $"{info.EngineName} {info.EngineVersion} · {info.FileName}";
        SelectedFileDescription.Text = info.Description;
        SelectedFileKind.Text = info.KindLabel.ToUpperInvariant();
        if (info.Kind == "ip")
        {
            KindPill.Background = Res("Brush.InfoSoft"); KindPill.BorderBrush = new SolidColorBrush(Color.FromRgb(37, 67, 87)); SelectedFileKind.Foreground = Res("Brush.Info");
            AddTitle.Text = "ДОБАВИТЬ IP-АДРЕС ИЛИ ПОДСЕТЬ";
            AddHint.Text = "Введите IPv4/IPv6 или CIDR: 1.2.3.4, 1.2.3.0/24, 2001:db8::/32. Можно несколько через запятую или пробел.";
            EntryPlaceholder.Text = "1.2.3.4/24 или 2001:db8::/32";
        }
        else
        {
            if (info.IsUserList)
            {
                KindPill.Background = Res("Brush.AccentSoft"); KindPill.BorderBrush = Res("Brush.AccentBorder"); SelectedFileKind.Foreground = Res("Brush.Accent");
            }
            else
            {
                KindPill.Background = Res("Brush.SurfaceAlt"); KindPill.BorderBrush = Res("Brush.Border"); SelectedFileKind.Foreground = Res("Brush.Muted");
            }
            AddTitle.Text = info.IsUserList ? "ДОБАВИТЬ ДОМЕН ИЛИ САЙТ" : "ДОБАВИТЬ ДОМЕН В СПИСОК";
            AddHint.Text = "Введите адрес сайта: example.com или https://site.ru/page. Можно несколько через запятую или пробел.";
            EntryPlaceholder.Text = "example.com или https://site.ru/page";
        }
    }

    private void ApplyFilter()
    {
        string query = SearchEntriesBox.Text.Trim();
        IEnumerable<string> source = _allEntries;
        if (query.Length > 0) source = source.Where(e => e.Contains(query, StringComparison.OrdinalIgnoreCase));
        _visibleEntries = source.ToList();
        EntriesList.ItemsSource = _visibleEntries;
        EntriesEmptyPanel.Visibility = _visibleEntries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        string countWord = RussianPlural(_allEntries.Count, "ЗАПИСЬ", "ЗАПИСИ", "ЗАПИСЕЙ");
        EntriesHeaderText.Text = query.Length == 0
            ? $"В ФАЙЛЕ · {_allEntries.Count} {countWord}"
            : $"НАЙДЕНО · {_visibleEntries.Count} ИЗ {_allEntries.Count}";
        if (_visibleEntries.Count == 0)
        {
            if (_allEntries.Count == 0)
            {
                EmptyEntriesTitle.Text = "В списке пока нет сайтов";
                EmptyEntriesSub.Text = _selected?.Kind == "ip" ? "Добавьте первый IP-адрес или подсеть в поле выше." : "Добавьте первый домен в поле выше — он сразу сохранится в файл.";
            }
            else
            {
                EmptyEntriesTitle.Text = "Ничего не найдено";
                EmptyEntriesSub.Text = "Попробуйте изменить запрос или очистите поле поиска.";
            }
        }
    }

    private void FilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _suppressSelection) return;
        if (FilesList.SelectedItem is not ListFileRow row) return;
        _selected = row.Info;
        HideFeedback();
        EntryInput.Clear();
        _ = LoadSelectedAsync("");
    }

    private void EntryInput_TextChanged(object sender, TextChangedEventArgs e)
        => EntryPlaceholder.Visibility = string.IsNullOrEmpty(EntryInput.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void SearchEntriesBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchEntriesBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilter();
    }

    private async void EntryInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await AddAsync(); }
    }

    private async void BtnAdd_Click(object sender, RoutedEventArgs e) => await AddAsync();

    private async Task AddAsync()
    {
        if (_busy || _selected is null) return;
        string raw = EntryInput.Text;
        if (string.IsNullOrWhiteSpace(raw))
        {
            ShowFeedback(_selected.Kind == "ip" ? "Введите IP-адрес или подсеть, например 1.2.3.4/24." : "Введите домен или ссылку на сайт, например example.com.", "Brush.Warn");
            EntryInput.Focus();
            return;
        }
        var info = _selected;
        SetBusy(true);
        HideFeedback();
        try
        {
            var result = await _host.Lists.AddEntriesAsync(info, raw);
            if (!result.Ok)
            {
                string message = result.Message;
                if (result.Errors.Count > 0) message += (message.Length > 0 ? " " : "") + string.Join("; ", result.Errors.Take(3));
                ShowFeedback(message, result.Duplicates > 0 ? "Brush.Warn" : "Brush.Danger");
                return;
            }
            if (result.Added > 0) EntryInput.Clear();
            await RefreshAsync(info.FileName, preserveSearch: true);
            string applyNote = await ApplyChangesAsync(info, result.Added > 0);
            string errorsPart = result.Errors.Count > 0 ? " · пропущено: " + string.Join("; ", result.Errors.Take(3)) : "";
            string text = result.Message + errorsPart + "." + applyNote;
            bool warning = result.Errors.Count > 0 || result.Added == 0;
            ShowFeedback(text, warning ? "Brush.Warn" : "Brush.Ok");
        }
        catch (Exception ex)
        {
            _host.Log.Error("СПИСКИ", "Ошибка добавления: " + ex.Message);
            ShowFeedback("Не удалось изменить список: " + ex.Message, "Brush.Danger");
        }
        finally { SetBusy(false); }
    }

    private async void RemoveEntry_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _selected is null) return;
        if ((sender as FrameworkElement)?.Tag is not string value) return;
        var info = _selected;
        SetBusy(true);
        HideFeedback();
        try
        {
            var result = await _host.Lists.RemoveEntriesAsync(info, new[] { value });
            if (!result.Ok) { ShowFeedback(result.Message, "Brush.Danger"); return; }
            await RefreshAsync(info.FileName, preserveSearch: true);
            string applyNote = await ApplyChangesAsync(info, true);
            ShowFeedback($"Удалено: {value}.{applyNote}", applyNote.Contains("Не удалось", StringComparison.OrdinalIgnoreCase) ? "Brush.Warn" : "Brush.Ok");
        }
        catch (Exception ex)
        {
            _host.Log.Error("СПИСКИ", "Ошибка удаления: " + ex.Message);
            ShowFeedback("Не удалось изменить список: " + ex.Message, "Brush.Danger");
        }
        finally { SetBusy(false); }
    }

    /// <summary>Reloads a running active-engine service so hostlist changes take effect immediately.</summary>
    private async Task<string> ApplyChangesAsync(ListFileInfo info, bool changed)
    {
        if (!changed) return "";
        var settings = _host.Bypass.Settings;
        var st = _host.Bypass.GetStatus();
        bool activeEngine = info.EngineId.Equals(settings.ActiveEngineId, StringComparison.OrdinalIgnoreCase);
        if (activeEngine && st.Running)
        {
            EditFeedback.Text = "Сохраняю и перезапускаю службу, чтобы изменения уже действовали…";
            EditFeedback.Foreground = Res("Brush.Muted");
            EditFeedback.Visibility = Visibility.Visible;
            var rr = await _host.Bypass.RestartAsync();
            return rr.Ok ? " Служба перезапущена — изменения уже действуют." : " Не удалось перезапустить службу: " + rr.Message;
        }
        if (activeEngine) return " Служба остановлена — изменения применятся при следующем запуске обхода.";
        return $" {info.EngineName} сейчас не активно — изменения применятся при запуске стратегии этого ядра.";
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        EntryInput.IsEnabled = !busy;
        BtnAdd.IsEnabled = !busy;
        FilesList.IsEnabled = !busy;
        EntriesList.IsEnabled = !busy;
        BtnOpenFolder.IsEnabled = !busy;
        BtnOpenNotepad.IsEnabled = !busy;
    }

    private void ShowFeedback(string text, string brushKey)
    {
        EditFeedback.Text = text;
        EditFeedback.Foreground = Res(brushKey);
        EditFeedback.Visibility = Visibility.Visible;
    }

    private void HideFeedback() => EditFeedback.Visibility = Visibility.Collapsed;

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        try { Process.Start(new ProcessStartInfo { FileName = Path.GetDirectoryName(_selected.FullPath)!, UseShellExecute = true }); }
        catch (Exception ex) { ShowFeedback("Не удалось открыть папку: " + ex.Message, "Brush.Danger"); }
    }

    private void BtnOpenNotepad_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_selected.FullPath}\"") { UseShellExecute = true }); }
        catch (Exception ex) { ShowFeedback("Не удалось открыть файл: " + ex.Message, "Brush.Danger"); }
    }

    private static string RussianPlural(int n, string one, string few, string many)
    {
        int m = n % 100;
        if (m is >= 11 and <= 14) return many;
        return (n % 10) switch { 1 => one, 2 or 3 or 4 => few, _ => many };
    }
}

public sealed class ListFileRow
{
    public ListFileInfo Info { get; set; } = null!;
    public string Title => Info.Title;
    public string FileName => Info.FileName;
    public string CountText => Info.CountText;
    public bool IsUserList => Info.IsUserList;
    public Brush TileBrush { get; set; } = Brushes.Transparent;
    public Brush IconBrush { get; set; } = Brushes.White;
    public override string ToString() => $"{Title} ({FileName})";
}
