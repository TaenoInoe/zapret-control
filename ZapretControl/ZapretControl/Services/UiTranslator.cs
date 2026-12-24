using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ZapretControl.Services;

/// <summary>Offline English catalog for the complete WPF surface (3.18 final localisation).
/// It translates final rendered strings, so service/Core messages, item templates and dynamic pages are covered
/// without changing the language of log files, strategy names, list contents or other user data.</summary>
public static class UiTranslator
{
    private sealed record Rule(string Original, string Translation, Regex Pattern);
    private sealed record TextState(string Original, string Translated);

    private static readonly Dictionary<string, string> Regular = new(StringComparer.Ordinal);
    private static readonly List<Rule> Templates = new();
    private static readonly Dictionary<DependencyObject, TextState> TextStates = new();
    private static readonly Dictionary<DependencyObject, TextState> ContentStates = new();
    private static readonly Dictionary<DependencyObject, TextState> TipStates = new();
    private static readonly Dictionary<DependencyObject, TextState> TitleStates = new();
    private static readonly Regex HasCyrillic = new("[А-Яа-яЁё]", RegexOptions.Compiled);
    private static readonly Regex Marker = new("ZXPH(\\d+)HXZ", RegexOptions.Compiled);
    private static readonly Regex RussianWord = new("[А-Яа-яЁё]+(?:-[А-Яа-яЁё]+)*", RegexOptions.Compiled);
    private static readonly Regex PurelyRussianText = new("^[\\d\\sА-Яа-яЁё.,:;!?%+·—()…«»\\\"'-]+$", RegexOptions.Compiled);
    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase);
    // Dynamic fragments produced by nested interpolation/plural helpers are not standalone source literals.
    // These reviewed glossary entries keep those clauses consistent; recursive capture translation handles nesting.
    private static readonly Dictionary<string, string> Manual = new(StringComparer.OrdinalIgnoreCase)
    {
        ["активна"]="active", ["активен"]="active", ["активно"]="active", ["локальный"]="local", ["локальная"]="local", ["локальное"]="local",
        ["ключ"]="key", ["ключа"]="key", ["ключи"]="keys", ["шлюз"]="gateway", ["шлюза"]="gateway", ["обход"]="bypass", ["обхода"]="bypass", ["обходом"]="bypass",
        ["стратегия"]="strategy", ["стратегии"]="strategies", ["стратегию"]="strategy", ["стратегией"]="strategy", ["стратегий"]="strategies", ["стратегиям"]="strategies",
        ["профиль"]="profile", ["профиля"]="profile", ["профилю"]="profile", ["профилей"]="profiles", ["профилями"]="profiles",
        ["уже"]="already", ["основной"]="primary", ["основного"]="primary", ["резервный"]="backup", ["резервного"]="backup", ["рекомендуется"]="recommended",
        ["проверено"]="checked", ["пароль"]="password", ["запущен"]="running", ["запущена"]="running", ["запущены"]="running", ["сохранён"]="saved", ["сохранена"]="saved",
        ["включён"]="enabled", ["включена"]="enabled", ["выключен"]="disabled", ["выключена"]="disabled", ["ошибка"]="error", ["ошибки"]="errors", ["ошибок"]="errors",
        ["изменён"]="modified", ["изменена"]="modified", ["изменено"]="modified", ["изменений"]="changes", ["выбранная"]="selected", ["личная"]="personal",
        ["локальный ключ"]="local key", ["обход: стратегия уже активна"]="bypass: strategy is already active", ["обход: выбранная стратегия больше не найдена"]="bypass: selected strategy was not found",
        ["основной Google DNS, резервный Cloudflare · рекомендуется"]="Primary Google DNS, backup Cloudflare · recommended",
        ["ядро"]="engine", ["ядра"]="engines", ["ядер"]="engines", ["новое"]="new", ["новый"]="new", ["новая"]="new", ["проверенное"]="verified", ["проверенный"]="verified", ["проверенная"]="verified",
        ["профили"]="profiles", ["быстрый"]="fast", ["отсев"]="screening", ["финалиста"]="finalists", ["финалистов"]="finalists",
        ["циан"]="Cyan", ["лайм"]="Lime", ["фиолетовый"]="Violet", ["голубой"]="Blue", ["янтарный"]="Amber", ["коралловый"]="Coral", ["розовый"]="Pink", ["свой цвет"]="Custom colour",
        ["расположение"]="Location", ["автоматически при входе в сеть"]="automatically when joining the network", ["Lua-профили"]="Lua profiles",
        ["Язык интерфейса переключён на English."]="Interface language switched to English.", ["Язык интерфейса переключён на русский."]="Interface language switched to Russian.",
        ["БЫСТРЫЕ РЕЖИМЫ"]="QUICK MODES", ["Три персональных ярлыка стратегий. Назначьте на режим выбранную в «Стратегиях» активную стратегию; запуск использует обычную службу Windows и не меняет DNS, Telegram или профили сети."]="Three personal strategy shortcuts. Assign the currently active strategy from Strategies to a mode; starting it uses the normal Windows service and does not change DNS, Telegram or network profiles.",
        ["ИГРЫ"]="GAMES", ["ВИДЕО"]="VIDEO", ["МИНИМУМ"]="MINIMUM", ["Запустить"]="Start", ["Назначить"]="Assign", ["Убрать назначение"]="Remove assignment", ["Назначенная стратегия"]="Assigned strategy",
        ["Назначить активную стратегию из раздела «Стратегии»"]="Assign the active strategy from the Strategies page",
        ["Проверяю Google и Cloudflare через DoH, DoT/853 и UDP/53. Настройки не изменяются…"]="Checking Google and Cloudflare via DoH, DoT/853 and UDP/53. Settings are not changed…",
        ["TLS не проверен"]="TLS validation failed", ["обрыв соединения"]="connection closed", ["некорректный ответ"]="invalid response",
        ["Защищённый TLS-канал и A-ответ example.com получены."]="Secure TLS channel established and example.com A answer received.",
        ["TLS-соединение установлено, но DNS-ответ не подтверждает работу резолвера."]="TLS connection established, but the DNS answer does not confirm a working resolver.",
        ["DoT-сервер вернул недопустимую длину DNS-сообщения."]="The DoT server returned an invalid DNS message length.",
        ["TLS/DNS-обмен по порту 853 не завершился за 5 секунд. Возможно, порт ограничен сетью."]="TLS/DNS exchange on port 853 did not finish within 5 seconds. The network may restrict this port.",
        ["Предыдущая версия"]="Previous version", ["Ищу предыдущую подписанную версию…"]="Looking for a previous signed version…", ["Откат недоступен"]="Rollback unavailable",
        ["Не удалось проверить откат"]="Could not check rollback availability", ["Ничего не загружено и не установлено."]="Nothing was downloaded or installed.",
        ["Описание выбранного релиза отсутствует."]="The selected release has no description.",
        ["Проверяю только стабильные релизы старше установленной версии и не ниже 3.19.0 — их схема настроек совместима с текущей."]="Checking only stable releases older than the installed version and not below 3.19.0, whose settings schema is compatible with the current one.",
        ["Это опубликованный ранее стабильный релиз. Его манифест проверен встроенным ключом; перед запуском установщик дополнительно сверяется по размеру и SHA-256."]="This is a previously published stable release. Its manifest was verified with the built-in key; the installer is also checked by size and SHA-256 before launch.",
        ["Проверить подписанные старые релизы (совместимость настроек 3.19+)"]="Check older signed releases (settings compatibility 3.19+)",
        ["Отменить загрузку"]="Cancel download", ["Отменяю…"]="Cancelling…", ["Отмена загрузки…"]="Cancelling download…", ["Загрузка отменена"]="Download cancelled",
        ["Отменяю загрузку и удаляю временный файл…"]="Cancelling the download and removing the temporary file…",
        ["Скачивание прервано пользователем. Установщик не запущен; недокачанный временный файл удалён. Полностью проверенный файл мог остаться в локальном кэше."]="Download cancelled by the user. The installer was not launched; the partial temporary file was removed. A fully verified file may remain in the local cache.",
        ["Отмена выполнена. Можно снова нажать кнопку установки или закрыть раздел."]="Cancelled. You can press Install again or close this page.",
        ["Прервать загрузку и не запускать установщик"]="Abort the download without launching the installer",
    };
    private static readonly Dictionary<string, string> ManualTemplates = new(StringComparer.Ordinal)
    {
        ["Применяю профиль «ZXPH0HXZ» для «ZXPH1HXZ» ZXPH2HXZ…"]="Applying profile “ZXPH0HXZ” for “ZXPH1HXZ” ZXPH2HXZ…",
    };
    private static DispatcherTimer? _timer;
    public static bool Loaded { get; private set; }
    public static string? LoadError { get; private set; }

    public static void Start()
    {
        Load();
        if (_timer is not null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(160) };
        _timer.Tick += (_, _) => Sweep();
        _timer.Start();
        Sweep();
    }

    private static void Load()
    {
        if (Loaded || LoadError is not null) return;
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            string? rn = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("en-regular.json", StringComparison.OrdinalIgnoreCase));
            string? tn = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("en-templates.json", StringComparison.OrdinalIgnoreCase));
            if (rn is null || tn is null) { LoadError = "translation resources are missing from this build"; return; }
            using (var s = asm.GetManifestResourceStream(rn)!) foreach (var p in JsonSerializer.Deserialize<Dictionary<string, string>>(s)!) Regular[p.Key] = p.Value;
            using (var s = asm.GetManifestResourceStream(tn)!) foreach (var p in JsonSerializer.Deserialize<Dictionary<string, string>>(s)!)
                Templates.Add(new Rule(p.Key, ManualTemplates.GetValueOrDefault(p.Key, p.Value), BuildRegex(p.Key)));
            // Long, specific templates first. Literal question marks in regex use Regex.Escape.
            Templates.Sort((a, b) => b.Original.Length.CompareTo(a.Original.Length));
            foreach (var p in Regular)
                if (RussianWord.IsMatch(p.Key) && RussianWord.Match(p.Key).Length == p.Key.Length) Words[p.Key] = p.Value;
            foreach (var p in Manual) { Regular[p.Key] = p.Value; Words[p.Key] = p.Value; }
            Loaded = true;
        }
        catch (Exception ex) { LoadError = ex.Message; }
    }

    private static Regex BuildRegex(string template)
    {
        var sb = new System.Text.StringBuilder("\\A");
        int pos = 0;
        foreach (Match m in Marker.Matches(template))
        {
            sb.Append(Regex.Escape(template[pos..m.Index])); sb.Append("(.+?)"); pos = m.Index + m.Length;
        }
        sb.Append(Regex.Escape(template[pos..])); sb.Append("\\z");
        return new Regex(sb.ToString(), RegexOptions.Singleline | RegexOptions.Compiled, TimeSpan.FromMilliseconds(80));
    }

    /// <summary>Translates one already-formatted interface string. Unknown text is left intact (safe for names/user data).</summary>
    public static string T(string? text)
    {
        if (string.IsNullOrEmpty(text) || !HasCyrillic.IsMatch(text)) return text ?? "";
        Load();
        if (!Localizer.IsEnglish) return text;
        string key = text.Trim();
        if (Regular.TryGetValue(key, out var exact)) return exact;
        foreach (var rule in Templates)
        {
            try
            {
                var m = rule.Pattern.Match(key); if (!m.Success) continue;
                string result = rule.Translation;
                // Interpolated values are user data/numbers/URLs and are never translated again.
                // Translate static parts only here. Interpolated captures are handled recursively below so a user's
                // network/profile name is never word-translated, while nested status phrases still are.
                string shell = TranslateWords(result, key);
                return Marker.Replace(shell, x => int.TryParse(x.Groups[1].Value, out int i) && i < m.Groups.Count - 1
                    ? (m.Groups[i + 1].Value.Length < key.Length ? T(m.Groups[i + 1].Value) : m.Groups[i + 1].Value) : x.Value);
            }
            catch (RegexMatchTimeoutException) { }
        }
        return TranslateWords(text, key);
    }

    private static string TranslateWords(string text, string original)
    {
        foreach (var p in Manual.Where(x => x.Key.Contains(' ') || x.Key.Contains('-')).OrderByDescending(x => x.Key.Length))
        {
            if (text.Contains(p.Key, StringComparison.OrdinalIgnoreCase))
                text = Regex.Replace(text, Regex.Escape(p.Key), _ => p.Value, RegexOptions.IgnoreCase);
        }
        var matches = RussianWord.Matches(text);
        if (matches.Count == 0) return text;
        var known = matches.Cast<Match>().Where(m => Words.ContainsKey(m.Value)).ToList();
        if (known.Count == 0) return text;
        // Do not alter a name/title that merely contains one Russian word (e.g. a user's network profile name).
        // Purely Russian count/status phrases and sentences with at least two known words are interface text.
        bool russianTemplate = PurelyRussianText.IsMatch(Marker.Replace(original, ""));
        bool labelWithValue = Regex.IsMatch(original, "^[А-Яа-яЁё][А-Яа-яЁё -]*:\\s");
        bool numericSuffix = Regex.IsMatch(original, "\\d+\\s+[А-Яа-яЁё]+$");
        if (known.Count < 2 && !russianTemplate && !labelWithValue && !numericSuffix) return text;
        return RussianWord.Replace(text, m =>
        {
            if (!Words.TryGetValue(m.Value, out var translated)) return m.Value;
            if (m.Value.Length > 0 && char.IsUpper(m.Value[0]) && translated.Length > 0) return char.ToUpperInvariant(translated[0]) + translated[1..];
            return translated;
        });
    }

    private static void Remap<TNode>(Dictionary<TNode, TextState> states, TNode item, string current, Action<TNode, string> apply) where TNode : class
    {
        if (states.TryGetValue(item, out var old) && old.Translated == current) return;
        string translated = T(current);
        if (translated == current) { states.Remove(item); return; }
        states[item] = new TextState(current, translated); apply(item, translated);
    }

    private static void Restore<TNode>(Dictionary<TNode, TextState> states, Action<TNode, string> apply) where TNode : class
    {
        foreach (var p in states) apply(p.Key, p.Value.Original);
        states.Clear();
    }

    public static void Sweep()
    {
        if (LoadError is not null) return;
        if (!Localizer.IsEnglish)
        {
            Restore(TextStates, (o, s) => ((TextBlock)o).SetCurrentValue(TextBlock.TextProperty, s));
            Restore(ContentStates, (o, s) => ((ContentControl)o).SetCurrentValue(ContentControl.ContentProperty, s));
            Restore(TipStates, (o, s) => ((FrameworkElement)o).SetCurrentValue(FrameworkElement.ToolTipProperty, s));
            Restore(TitleStates, (o, s) => ((Window)o).SetCurrentValue(Window.TitleProperty, s));
            return;
        }
        foreach (Window w in Application.Current.Windows)
        {
            try { if (w.Title.Length > 0) Remap(TitleStates, w, w.Title, (o, s) => ((Window)o).SetCurrentValue(Window.TitleProperty, s)); } catch { }
            Walk(w, new HashSet<DependencyObject>());
        }
    }

    private static void Walk(DependencyObject node, HashSet<DependencyObject> seen)
    {
        if (!seen.Add(node)) return;
        try
        {
            if (node is TextBlock tb) Remap(TextStates, tb, tb.Text, (o, s) => ((TextBlock)o).SetCurrentValue(TextBlock.TextProperty, s));
            else if (node is ContentControl cc && cc.Content is string content) Remap(ContentStates, cc, content, (o, s) => ((ContentControl)o).SetCurrentValue(ContentControl.ContentProperty, s));
            if (node is FrameworkElement fe && fe.ToolTip is string tip) Remap(TipStates, fe, tip, (o, s) => ((FrameworkElement)o).SetCurrentValue(FrameworkElement.ToolTipProperty, s));
        }
        catch { }
        try
        {
            foreach (object child in LogicalTreeHelper.GetChildren(node)) if (child is DependencyObject d) Walk(d, seen);
        }
        catch { }
        try
        {
            // Logical tree can omit elements created inside templates; include the visual tree for those.
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++) Walk(System.Windows.Media.VisualTreeHelper.GetChild(node, i), seen);
        }
        catch { }
    }

    public static string Message(string? text) => Localizer.IsEnglish ? T(text) : text ?? "";
    public static MessageBoxResult MsgBox(string text) => MessageBox.Show(Message(text));
    public static MessageBoxResult MsgBox(string text, string caption) => MessageBox.Show(Message(text), Localizer.IsEnglish ? T(caption) : caption);
    public static MessageBoxResult MsgBox(string text, string caption, MessageBoxButton button) => MessageBox.Show(Message(text), Localizer.IsEnglish ? T(caption) : caption, button);
    public static MessageBoxResult MsgBox(string text, string caption, MessageBoxButton button, MessageBoxImage icon) => MessageBox.Show(Message(text), Localizer.IsEnglish ? T(caption) : caption, button, icon);
    public static MessageBoxResult MsgBox(string text, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult) => MessageBox.Show(Message(text), Localizer.IsEnglish ? T(caption) : caption, button, icon, defaultResult);
    public static MessageBoxResult MsgBox(Window owner, string text) => MessageBox.Show(owner, Message(text));
    public static MessageBoxResult MsgBox(Window owner, string text, string caption) => MessageBox.Show(owner, Message(text), Localizer.IsEnglish ? T(caption) : caption);
    public static MessageBoxResult MsgBox(Window owner, string text, string caption, MessageBoxButton button) => MessageBox.Show(owner, Message(text), Localizer.IsEnglish ? T(caption) : caption, button);
    public static MessageBoxResult MsgBox(Window owner, string text, string caption, MessageBoxButton button, MessageBoxImage icon) => MessageBox.Show(owner, Message(text), Localizer.IsEnglish ? T(caption) : caption, button, icon);
    public static MessageBoxResult MsgBox(Window owner, string text, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult) => MessageBox.Show(owner, Message(text), Localizer.IsEnglish ? T(caption) : caption, button, icon, defaultResult);
}
