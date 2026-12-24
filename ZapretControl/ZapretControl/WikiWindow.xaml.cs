using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ZapretControl.Services;

namespace ZapretControl;

public partial class WikiWindow : Window
{
    private readonly List<WikiArticle> _all = (Localizer.IsEnglish ? WikiContentEn.Articles : WikiContent.Articles).ToList();
    private readonly ObservableCollection<WikiArticle> _filtered = new();
    private bool _updating;

    public WikiWindow()
    {
        InitializeComponent();
        ArticlesList.ItemsSource = _filtered;
        FooterLeft.Text = $"© 2026 Taeno · Zapret Control Panel {AppHost.AppVersion} · встроенная справка, работает без интернета";
        _updating = true;
        foreach (var article in _all) _filtered.Add(article);
        _updating = false;
        FoundCountText.Text = $"Статей: {_all.Count}";
        if (_filtered.Count > 0)
        {
            _updating = true;
            ArticlesList.SelectedIndex = 0;
            _updating = false;
            RenderArticle(_filtered[0]);
        }
        Loaded += (_, _) => { DocViewer.Focus(); };
    }

    private static Brush B(string key) => (Brush)Application.Current.FindResource(key);
    private static FontFamily F(string key) => (FontFamily)Application.Current.FindResource(key);

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        else if (e.Key == Key.F && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string previousTitle = (ArticlesList.SelectedItem as WikiArticle)?.Title ?? "";
        var tokens = SearchBox.Text.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var matched = _all.Where(a => tokens.All(t => (a.Title + "\n" + a.Body).Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();
        _updating = true;
        _filtered.Clear();
        foreach (var a in matched) _filtered.Add(a);
        var choose = matched.FirstOrDefault(a => a.Title == previousTitle) ?? matched.FirstOrDefault();
        ArticlesList.SelectedItem = choose;
        _updating = false;
        FoundCountText.Text = tokens.Length == 0 ? $"Статей: {_all.Count}" : $"Найдено: {matched.Count} из {_all.Count}";
        if (choose is null) RenderEmpty(tokens.Length > 0 ? "Ничего не найдено" : "Нет статей");
        else RenderArticle(choose);
    }

    private void ArticlesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating) return;
        if (ArticlesList.SelectedItem is WikiArticle article) RenderArticle(article);
    }

    private FlowDocument CreateDocument()
        => new()
        {
            PagePadding = new Thickness(28, 22, 28, 28), ColumnWidth = 3000,
            FontFamily = F("Font.Ui"), FontSize = 13.5, Foreground = B("Brush.TextSoft"), Background = Brushes.Transparent,
            TextAlignment = TextAlignment.Left,
        };

    private void RenderEmpty(string title)
    {
        var doc = CreateDocument();
        doc.Blocks.Add(new Paragraph(new Run(title)) { FontFamily = F("Font.Display"), FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = B("Brush.Text"), Margin = new Thickness(0, 0, 0, 8) });
        doc.Blocks.Add(new Paragraph(new Run("Попробуйте изменить запрос или очистите поле поиска слева. Поиск идёт по названиям и тексту всех статей.")) { Foreground = B("Brush.Muted"), LineHeight = 21 });
        DocViewer.Document = doc;
    }

    private void RenderArticle(WikiArticle article)
    {
        var doc = CreateDocument();
        doc.Blocks.Add(new Paragraph(new Run(article.Title))
        {
            FontFamily = F("Font.Display"), FontSize = 28, FontWeight = FontWeights.SemiBold, Foreground = B("Brush.Text"),
            Margin = new Thickness(0, 0, 0, 10), LineHeight = 34,
        });
        var lines = article.Body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        List? currentList = null;
        bool currentOrdered = false;
        bool seenHeading = false;
        foreach (var raw in lines)
        {
            string line = raw.TrimEnd();
            string t = line.Trim();
            if (t.Length == 0) { currentList = null; continue; }
            if (t.StartsWith("## ", StringComparison.Ordinal))
            {
                currentList = null; seenHeading = true;
                doc.Blocks.Add(new Paragraph(new Run(t[3..]))
                {
                    FontFamily = F("Font.Display"), FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = B("Brush.Text"),
                    Margin = new Thickness(0, 15, 0, 7), LineHeight = 24,
                });
                continue;
            }
            if (!seenHeading)
            {
                var lead = new Paragraph { Margin = new Thickness(0, 0, 0, 13), LineHeight = 22, FontSize = 14, Foreground = B("Brush.TextSoft") };
                AddInlines(lead, t);
                doc.Blocks.Add(lead);
                continue;
            }
            if (t.StartsWith("! ", StringComparison.Ordinal) || t.StartsWith("> ", StringComparison.Ordinal))
            {
                currentList = null;
                bool important = t.StartsWith("! ", StringComparison.Ordinal);
                string body = t[2..];
                var note = new Paragraph
                {
                    Background = B("Brush.SurfaceDeep"), BorderBrush = B(important ? "Brush.AccentBorder" : "Brush.Border"), BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(13, 10, 13, 10), Margin = new Thickness(0, 4, 0, 12), LineHeight = 21,
                };
                var prefix = new Run(important ? "Важно. " : "Совет. ") { FontWeight = FontWeights.SemiBold, Foreground = B(important ? "Brush.Accent" : "Brush.Info") };
                note.Inlines.Add(prefix);
                AddInlines(note, body);
                doc.Blocks.Add(note);
                continue;
            }
            if (t.StartsWith("- ", StringComparison.Ordinal))
            {
                if (currentList is null || currentOrdered)
                {
                    currentList = new List { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(0, 1, 0, 9), MarkerOffset = 15 };
                    currentOrdered = false; doc.Blocks.Add(currentList);
                }
                AddListItem(currentList, t[2..]);
                continue;
            }
            int dot = t.IndexOf('.');
            if (dot > 0 && dot <= 2 && t.Length > dot + 1 && t[dot + 1] == ' ' && t[..dot].All(char.IsDigit))
            {
                if (currentList is null || !currentOrdered)
                {
                    currentList = new List { MarkerStyle = TextMarkerStyle.Decimal, Margin = new Thickness(0, 1, 0, 9), MarkerOffset = 16 };
                    currentOrdered = true; doc.Blocks.Add(currentList);
                }
                AddListItem(currentList, t[(dot + 2)..]);
                continue;
            }
            currentList = null;
            var p = new Paragraph { Margin = new Thickness(0, 0, 0, 9), LineHeight = 21 };
            AddInlines(p, t);
            doc.Blocks.Add(p);
        }
        DocViewer.Document = doc;
    }

    private static void AddListItem(List list, string text)
    {
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, 4), LineHeight = 21 };
        AddInlines(p, text);
        list.ListItems.Add(new ListItem(p));
    }

    private static void AddInlines(Paragraph paragraph, string text)
    {
        var buffer = new StringBuilder();
        bool strong = false;
        void Flush()
        {
            if (buffer.Length == 0) return;
            var run = new Run(buffer.ToString());
            if (strong) { run.FontWeight = FontWeights.SemiBold; run.Foreground = B("Brush.Text"); }
            paragraph.Inlines.Add(run);
            buffer.Clear();
        }
        for (int i = 0; i < text.Length; i++)
        {
            if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
            {
                Flush(); strong = !strong; i++;
                continue;
            }
            if (text[i] == '`')
            {
                int end = text.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    Flush();
                    paragraph.Inlines.Add(new Run(text[(i + 1)..end])
                    {
                        FontFamily = F("Font.Mono"), FontSize = 12.2, Foreground = B("Brush.Accent"), Background = B("Brush.SurfaceAlt"),
                    });
                    i = end;
                    continue;
                }
            }
            buffer.Append(text[i]);
        }
        Flush();
    }
}
