using System.Collections.Specialized;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ZapretControl.Views;

public partial class JournalView : UserControl
{
    private const int MaxVisible = 1500;
    private readonly AppHost _host;
    private readonly ObservableCollection<LogEntry> _entries = new();
    private bool _ready;

    public JournalView(AppHost host)
    {
        InitializeComponent();
        _host = host;
        LogList.ItemsSource = _entries;
        _entries.CollectionChanged += Entries_Changed;
        foreach (var e in host.Log.Snapshot().TakeLast(MaxVisible)) _entries.Add(e);
        _ready = true;
        host.Log.EntryAdded += OnLogAdded;
        UpdateCount();
        Unloaded += (_, _) => { /* view lives for the whole app lifetime; subscription stays for live count */ };
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    private void OnLogAdded(LogEntry e)
    {
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(() => Add(e)));
    }

    private void Add(LogEntry e)
    {
        _entries.Add(e);
        while (_entries.Count > MaxVisible) _entries.RemoveAt(0);
        UpdateCount();
    }

    private void Entries_Changed(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_ready || !IsVisible || _entries.Count == 0) return;
        try { LogList.ScrollIntoView(_entries[^1]); } catch { }
    }

    public Task OnShownAsync()
    {
        UpdateCount();
        if (_entries.Count > 0)
        {
            try { LogList.ScrollIntoView(_entries[^1]); } catch { }
        }
        return Task.CompletedTask;
    }

    private void UpdateCount()
    {
        LogCountText.Text = _entries.Count == 0 ? "0 записей" : $"{_entries.Count} {Plural(_entries.Count, "запись", "записи", "записей")}";
        EmptyPanel.Visibility = _entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LogList.Visibility = _entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string Plural(int n, string one, string few, string many)
    {
        int m = n % 100;
        if (m is >= 11 and <= 14) return many;
        return (n % 10) switch { 1 => one, 2 or 3 or 4 => few, _ => many };
    }

    private void Feedback(string text, string key = "Brush.Ok")
    {
        JournalFeedback.Text = text; JournalFeedback.Foreground = Res(key);
    }

    private void BtnClear_Click(object sender, RoutedEventArgs e)
    {
        _entries.Clear(); UpdateCount(); Feedback("Экран очищен. Файлы журнала на диске сохранены.");
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = string.Join(Environment.NewLine, _entries.Select(x => x.FullText));
            if (text.Length == 0) { Feedback("Журнал пуст.", "Brush.Warn"); return; }
            Clipboard.SetText(text);
            Feedback("Журнал скопирован в буфер обмена.");
        }
        catch (Exception ex) { Feedback("Не удалось скопировать: " + ex.Message, "Brush.Danger"); }
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new SaveFileDialog
            {
                Title = "Сохранить журнал Zapret Control Panel",
                FileName = $"ZapretControl-журнал-{DateTime.Now:yyyyMMdd-HHmm}.txt",
                Filter = "Текстовый файл (*.txt)|*.txt|Все файлы (*.*)|*.*",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                AddExtension = true, DefaultExt = ".txt", OverwritePrompt = true,
            };
            if (dlg.ShowDialog() != true) return;
            File.WriteAllText(dlg.FileName, _host.Log.ReadAllForExport(), new UTF8Encoding(true));
            Feedback("Сохранено: " + Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex) { Feedback("Не удалось сохранить: " + ex.Message, "Brush.Danger"); }
    }

    private void BtnFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _host.Paths.LogsDir, UseShellExecute = true });
        }
        catch (Exception ex) { Feedback("Не удалось открыть папку: " + ex.Message, "Brush.Danger"); }
    }
}
