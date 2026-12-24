using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Navigation;
using ZapretControl.Services;

namespace ZapretControl.Views;

public partial class UpdatesView : UserControl
{
    private readonly AppHost _host;
    private bool _ready;
    private bool _busy;
    private bool _autoTried;
    private AppUpdateInfo? _info;
    private CancellationTokenSource? _downloadCts;

    public UpdatesView(AppHost host)
    {
        InitializeComponent();
        _host = host;
        CurrentVersionText.Text = $"Установлена версия {AppHost.AppVersion}";
        RepoBox.Text = host.Bypass.Settings.UpdateRepo ?? "";
        AutoCheckToggle.IsChecked = host.Bypass.Settings.CheckAppUpdates;
        PrereleaseToggle.IsChecked = host.Bypass.Settings.IncludePrereleaseUpdates;
        _ready = true;
        UpdatePlaceholder();
        UpdateTokenUi();
        RefreshLastCheckText();
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    public async Task OnShownAsync()
    {
        UpdateTokenUi();
        if (_autoTried) return;
        _autoTried = true;
        if (_host.Bypass.Settings.CheckAppUpdates && SelfUpdateService.IsValidRepo(RepoBox.Text))
            await CheckAsync();
    }

    private void RefreshLastCheckText()
    {
        var utc = _host.Bypass.Settings.LastAppUpdateCheckUtc;
        LastCheckText.Text = utc.HasValue ? $"Последняя проверка: {utc.Value.ToLocalTime():dd.MM.yyyy HH:mm}" : "Проверок ещё не было.";
    }

    private void UpdatePlaceholder()
    {
        if (RepoPlaceholder is null || RepoBox is null) return;
        RepoPlaceholder.Visibility = string.IsNullOrEmpty(RepoBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTokenUi()
    {
        if (TokenStatusText is null || TokenBox is null) return;
        bool custom = _host.Secrets.HasStoredToken;
        TokenDot.Fill = Res(custom ? "Brush.Ok" : "Brush.Muted");
        TokenStatusText.Text = custom ? "Личный токен сохранён · DPAPI" : "Не требуется · публичные релизы читаются анонимно";
        BtnClearToken.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        TokenPlaceholder.Text = custom ? "Оставьте пустым, чтобы не менять" : "Необязательно · github_pat_…";
        TokenPlaceholder.Visibility = TokenBox.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RepoBox_TextChanged(object sender, TextChangedEventArgs e) => UpdatePlaceholder();

    private void TokenBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (TokenPlaceholder is null) return;
        TokenPlaceholder.Visibility = string.IsNullOrEmpty(TokenBox.Password) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BtnCheck.IsEnabled = !busy;
        BtnSaveSource.IsEnabled = !busy;
        BtnClearToken.IsEnabled = !busy;
        BtnInstall.IsEnabled = !busy && (_info?.HasUpdate == true || _info?.IsRollback == true);
        BtnRollback.IsEnabled = !busy;
        BtnCancel.IsEnabled = _downloadCts is not null && !_downloadCts.IsCancellationRequested;
        RepoBox.IsEnabled = !busy;
        TokenBox.IsEnabled = !busy;
        AutoCheckToggle.IsEnabled = !busy;
        PrereleaseToggle.IsEnabled = !busy;
    }

    private void ShowFeedback(string text, string brushKey, TextBlock? target = null)
    {
        target ??= UpdateFeedback;
        target.Text = text;
        target.Foreground = Res(brushKey);
        target.Visibility = Visibility.Visible;
    }

    private void BtnSaveSource_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        string repo = RepoBox.Text.Trim().Trim('/');
        if (repo.Length > 0 && !SelfUpdateService.IsValidRepo(repo))
        {
            ShowFeedback("Укажите репозиторий в формате владелец/название, например TaenoInoe/zapret-control-panel. Без пробелов и ссылки.", "Brush.Danger", SourceFeedback);
            return;
        }
        string token = TokenBox.Password.Trim();
        try
        {
            if (token.Length > 0) { _host.Secrets.SaveToken(token); TokenBox.Clear(); }
        }
        catch (Exception ex)
        {
            ShowFeedback("Не удалось сохранить токен: " + ex.Message, "Brush.Danger", SourceFeedback);
            return;
        }
        RepoBox.Text = repo;
        _host.Bypass.Settings.UpdateRepo = repo;
        _host.Store.Save(_host.Bypass.Settings);
        UpdateTokenUi();
        string msg = repo.Length == 0 ? "Адрес репозитория очищен." : token.Length > 0 ? $"Канал сохранён: {repo}. Свой токен зашифрован и готов к проверке." : _host.Secrets.HasStoredToken ? $"Канал сохранён: {repo}. Используется ваш сохранённый токен." : $"Публичный канал {repo} сохранён. Проверка работает без токена.";
        ShowFeedback(msg, "Brush.Ok", SourceFeedback);
        _host.Log.Info("ОБНОВЛЕНИЯ", repo.Length == 0 ? "Адрес репозитория обновлений очищен." : $"Настроен канал обновлений: {repo}.");
    }

    private void BtnClearToken_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _host.Secrets.ClearToken();
        TokenBox.Clear();
        UpdateTokenUi();
        ShowFeedback(_host.Secrets.HasStoredToken ? "Не удалось удалить сохранённый токен." : "Личный токен удалён с этого компьютера. Публичные релизы читаются без токена.", _host.Secrets.HasStoredToken ? "Brush.Danger" : "Brush.Ok", SourceFeedback);
    }

    private void SourceOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _host.Bypass.Settings.CheckAppUpdates = AutoCheckToggle.IsChecked == true;
        _host.Bypass.Settings.IncludePrereleaseUpdates = PrereleaseToggle.IsChecked == true;
        _host.Store.Save(_host.Bypass.Settings);
    }

    private async void BtnCheck_Click(object sender, RoutedEventArgs e) => await CheckAsync();

    private async Task CheckAsync()
    {
        if (_busy) return;
        string repo = RepoBox.Text.Trim().Trim('/');
        if (!SelfUpdateService.IsValidRepo(repo))
        {
            StatusTitle.Text = "Канал ещё не настроен";
            StatusTitle.Foreground = Res("Brush.Warn");
            StatusMessage.Text = "Укажите публичный GitHub-репозиторий справа и сохраните канал. Затем нажмите «Проверить обновления».";
            StatusMessage.Foreground = Res("Brush.TextSoft");
            return;
        }
        string token = _host.Secrets.LoadToken();
        _info = null;
        SetBusy(true);
        UpdateFeedback.Visibility = Visibility.Collapsed;
        ReleaseCard.Visibility = Visibility.Collapsed;
        BtnInstall.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Collapsed;
        StatusTitle.Text = "Проверяю публичные релизы GitHub…";
        StatusTitle.Foreground = Res("Brush.Text");
        StatusMessage.Text = "Запрашиваю релизы, выбираю подходящий и проверяю подпись манифеста встроенным ключом.";
        StatusMessage.Foreground = Res("Brush.Muted");
        BtnCheckText.Text = "Проверяю…";
        try
        {
            var settings = _host.Bypass.Settings;
            var info = await _host.SelfUpdates.CheckAsync(repo, token, settings.IncludePrereleaseUpdates, AppHost.AppVersion);
            _info = info;
            settings.LastAppUpdateCheckUtc = DateTime.UtcNow;
            _host.Store.Save(settings);
            RefreshLastCheckText();
            if (!info.Ok)
            {
                StatusTitle.Text = "Проверка не удалась";
                StatusTitle.Foreground = Res("Brush.Danger");
                StatusMessage.Text = info.Message;
                StatusMessage.Foreground = Res("Brush.TextSoft");
                ShowFeedback("Обновление не загружено. Проверьте адрес репозитория и подключение к GitHub; для приватного канала может понадобиться свой токен.", "Brush.Muted");
                _host.Log.Warn("ОБНОВЛЕНИЯ", "Проверка обновлений не удалась: " + info.Message);
                return;
            }
            if (!info.HasUpdate)
            {
                StatusTitle.Text = "Установлена актуальная версия";
                StatusTitle.Foreground = Res("Brush.Ok");
                StatusMessage.Text = info.Message;
                StatusMessage.Foreground = Res("Brush.TextSoft");
                ShowFeedback($"Проверено по каналу {repo}.", "Brush.Ok");
                _host.Log.Info("ОБНОВЛЕНИЯ", info.Message);
                return;
            }
            StatusTitle.Text = $"Доступно обновление {info.LatestVersion}";
            StatusTitle.Foreground = Res("Brush.Accent");
            StatusMessage.Text = info.Prerelease ? "Это предварительная версия из канала pre-release. Она также прошла проверку подписи." : "Релиз подписан действующим ключом. Можно скачать и установить.";
            StatusMessage.Foreground = Res("Brush.TextSoft");
            ReleaseTitle.Text = info.ReleaseName;
            RenderReleaseNotes(string.IsNullOrWhiteSpace(info.Notes) ? "Автор релиза не приложил описание изменений." : info.Notes);
            string published = DateTime.TryParse(info.PublishedAt, out var dt) ? dt.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : info.PublishedAt;
            ReleaseMeta.Text = $"Версия {info.LatestVersion} · {info.InstallerSize / 1048576.0:0.0} МБ · опубликовано {(published.Length > 0 ? published : "—")}";
            ReleaseCard.Visibility = Visibility.Visible;
            BtnInstallText.Text = $"Скачать и установить · {info.InstallerSize / 1048576.0:0.0} МБ";
            BtnInstall.Visibility = Visibility.Visible;
            ShowFeedback("Подпись манифеста проверена. Установщик будет проверен по SHA-256 перед запуском.", "Brush.Ok");
            _host.Log.Success("ОБНОВЛЕНИЯ", $"Доступно подписанное обновление {info.LatestVersion} (установлена {AppHost.AppVersion}).");
        }
        catch (Exception ex)
        {
            StatusTitle.Text = "Не удалось проверить обновления";
            StatusTitle.Foreground = Res("Brush.Danger");
            StatusMessage.Text = ex.Message;
            StatusMessage.Foreground = Res("Brush.TextSoft");
            _host.Log.Error("ОБНОВЛЕНИЯ", "Ошибка проверки: " + ex.Message);
        }
        finally
        {
            BtnCheckText.Text = "Проверить обновления";
            SetBusy(false);
        }
    }

    /// <summary>Renders the signed release notes as native FlowDocument blocks instead of raw Markdown.</summary>
    private void RenderReleaseNotes(string markdown)
    {
        var doc = new FlowDocument { PagePadding = new Thickness(0), FontFamily = (FontFamily)Application.Current.FindResource("Font.Ui"), FontSize = 12.8, Foreground = Res("Brush.TextSoft") };
        var blocks = ReleaseNotesMarkdown.Parse(markdown);
        if (blocks.Count == 0) blocks.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Paragraph, Inlines = new() { new MarkdownInline { Text = markdown } } });
        foreach (var block in blocks)
        {
            var p = new Paragraph { Margin = new Thickness(0, 2, 0, 3), LineHeight = 20 };
            switch (block.Kind)
            {
                case MarkdownBlockKind.Heading1:
                    p.FontSize = 17.5; p.FontWeight = FontWeights.SemiBold; p.Foreground = Res("Brush.Text"); p.Margin = new Thickness(0, 0, 0, 5); p.LineHeight = 24; break;
                case MarkdownBlockKind.Heading2:
                    p.FontSize = 14.5; p.FontWeight = FontWeights.SemiBold; p.Foreground = Res("Brush.Accent"); p.Margin = new Thickness(0, 10, 0, 3); p.LineHeight = 21; break;
                case MarkdownBlockKind.Heading3:
                    p.FontSize = 13; p.FontWeight = FontWeights.SemiBold; p.Foreground = Res("Brush.Text"); p.Margin = new Thickness(0, 8, 0, 2); break;
                case MarkdownBlockKind.Bullet:
                    p.Margin = new Thickness(14, 2, 0, 2); p.TextIndent = -12;
                    p.Inlines.Add(new Run("•  ") { Foreground = Res("Brush.Accent"), FontWeight = FontWeights.Bold }); break;
                case MarkdownBlockKind.Numbered:
                    p.Margin = new Thickness(17, 2, 0, 2); p.TextIndent = -16;
                    p.Inlines.Add(new Run(block.Number + ".  ") { Foreground = Res("Brush.Accent"), FontWeight = FontWeights.SemiBold }); break;
                case MarkdownBlockKind.Quote:
                    p.Margin = new Thickness(5, 3, 0, 3); p.FontStyle = FontStyles.Italic;
                    p.Inlines.Add(new Run("▎ ") { Foreground = Res("Brush.Accent") }); break;
            }
            foreach (var inline in block.Inlines)
            {
                if (inline.LinkUrl.Length > 0)
                {
                    var link = new Hyperlink(new Run(inline.Text)) { NavigateUri = new Uri(inline.LinkUrl), Foreground = Res("Brush.Accent"), FontWeight = inline.Bold ? FontWeights.SemiBold : FontWeights.Normal };
                    link.RequestNavigate += (_, args) =>
                    {
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true }); args.Handled = true; } catch { }
                    };
                    p.Inlines.Add(link);
                    continue;
                }
                var run = new Run(inline.Text)
                {
                    FontWeight = inline.Bold ? FontWeights.SemiBold : FontWeights.Normal,
                    FontStyle = inline.Italic ? FontStyles.Italic : FontStyles.Normal,
                };
                if (inline.Code)
                {
                    run.FontFamily = (FontFamily)Application.Current.FindResource("Font.Mono");
                    run.FontSize = 12.3;
                    run.Foreground = Res("Brush.Accent");
                    run.Background = Res("Brush.SurfaceAlt");
                }
                p.Inlines.Add(run);
            }
            doc.Blocks.Add(p);
        }
        ReleaseNotes.Document = doc;
    }

    /// <summary>Explicit rollback: only an older stable signed release with settings schema compatible with 3.19+ is offered.
    /// The same signature, size and SHA-256 checks as for an update are mandatory before launching the installer.</summary>
    private async void BtnRollback_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        string repo = RepoBox.Text.Trim().Trim('/');
        if (!SelfUpdateService.IsValidRepo(repo)) { ShowFeedback("Сначала укажите корректный публичный репозиторий канала.", "Brush.Warn"); return; }
        _info = null; SetBusy(true); UpdateFeedback.Visibility = Visibility.Collapsed; ReleaseCard.Visibility = Visibility.Collapsed; BtnInstall.Visibility = Visibility.Collapsed; ProgressPanel.Visibility = Visibility.Collapsed;
        StatusTitle.Text = "Ищу предыдущую подписанную версию…"; StatusTitle.Foreground = Res("Brush.Text");
        StatusMessage.Text = "Проверяю только стабильные релизы старше установленной версии и не ниже 3.19.0 — их схема настроек совместима с текущей.";
        try
        {
            var info = await _host.SelfUpdates.CheckAsync(repo, _host.Secrets.LoadToken(), false, AppHost.AppVersion, default, rollback: true);
            _info = info;
            if (!info.Ok)
            {
                StatusTitle.Text = "Откат недоступен"; StatusTitle.Foreground = Res("Brush.Warn"); StatusMessage.Text = info.Message;
                ShowFeedback("Ничего не загружено и не установлено.", "Brush.Muted"); _host.Log.Info("ОБНОВЛЕНИЯ", "Откат не предложен: " + info.Message); return;
            }
            StatusTitle.Text = $"Доступен откат на {info.LatestVersion}"; StatusTitle.Foreground = Res("Brush.Accent");
            StatusMessage.Text = "Это опубликованный ранее стабильный релиз. Его манифест проверен встроенным ключом; перед запуском установщик дополнительно сверяется по размеру и SHA-256.";
            ReleaseTitle.Text = info.ReleaseName;
            RenderReleaseNotes(string.IsNullOrWhiteSpace(info.Notes) ? "Описание выбранного релиза отсутствует." : info.Notes);
            string published = DateTime.TryParse(info.PublishedAt, out var dt) ? dt.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : info.PublishedAt;
            ReleaseMeta.Text = $"Откат · версия {info.LatestVersion} · {info.InstallerSize / 1048576.0:0.0} МБ · опубликовано {(published.Length > 0 ? published : "—")}";
            ReleaseCard.Visibility = Visibility.Visible;
            BtnInstallText.Text = $"Установить {info.LatestVersion} · {info.InstallerSize / 1048576.0:0.0} МБ"; BtnInstall.Visibility = Visibility.Visible;
            ShowFeedback("Откат заменит программу в Program Files. Настройки, личные списки и стратегии сохраняются; после отката автоматические обновления снова будут предлагать новую версию.", "Brush.Ok");
            _host.Log.Info("ОБНОВЛЕНИЯ", $"Предложен подписанный откат на {info.LatestVersion} (установлена {AppHost.AppVersion}).");
        }
        catch (Exception ex) { StatusTitle.Text = "Не удалось проверить откат"; StatusTitle.Foreground = Res("Brush.Danger"); StatusMessage.Text = ex.Message; _host.Log.Error("ОБНОВЛЕНИЯ", "Ошибка проверки отката: " + ex.Message); }
        finally { SetBusy(false); }
    }

    private async void BtnInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _info is null || (!_info.HasUpdate && !_info.IsRollback)) return;
        var cts = new CancellationTokenSource();
        _downloadCts = cts;
        string token = _host.Secrets.LoadToken();
        SetBusy(true);
        BtnInstall.IsEnabled = false;
        BtnCancelText.Text = "Отменить загрузку";
        BtnCancel.Visibility = Visibility.Visible;
        BtnCancel.IsEnabled = true;
        UpdateFeedback.Visibility = Visibility.Collapsed;
        ReleaseCard.Visibility = Visibility.Collapsed;
        StatusTitle.Text = $"Скачиваю Zapret Control Panel {_info.LatestVersion}…";
        StatusTitle.Foreground = Res("Brush.Accent");
        StatusMessage.Text = "После загрузки проверю размер и SHA-256. Неподходящий файл будет удалён и не запустится.";
        StatusMessage.Foreground = Res("Brush.TextSoft");
        ProgressPanel.Visibility = Visibility.Visible;
        DownloadProgress.Value = 0;
        ProgressText.Text = "Подключаюсь к GitHub…";
        BtnInstallText.Text = "Скачивание…";
        try
        {
            var progress = new Progress<double>(p =>
            {
                DownloadProgress.Value = p * 100;
                ProgressText.Text = p >= 1 ? "Загрузка завершена · проверяю SHA-256…" : $"Скачано {p * 100:0}% из {_info.InstallerSize / 1048576.0:0.0} МБ";
            });
            var info = _info;
            string path = await _host.SelfUpdates.DownloadInstallerAsync(info, token, progress, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            DownloadProgress.Value = 100;
            ProgressText.Text = "SHA-256 совпадает с подписанным манифестом.";
            StatusTitle.Text = "Установщик проверен";
            StatusTitle.Foreground = Res("Brush.Ok");
            StatusMessage.Text = $"Файл {info.AssetName} прошёл проверку целостности. Запускаю тихую установку и перезапуск приложения.";
            StatusMessage.Foreground = Res("Brush.TextSoft");
            ShowFeedback("Приложение закроется на время установки и откроется уже в новой версии. Обход продолжит работать как служба Windows.", "Brush.Ok");
            await Task.Delay(700, cts.Token);
            BtnCancel.Visibility = Visibility.Collapsed;
            var launched = _host.SelfUpdates.LaunchInstallerAndRestart(path);
            if (!launched.Ok)
            {
                ShowFeedback(launched.Message, "Brush.Danger");
                StatusTitle.Text = "Не удалось запустить установщик";
                StatusTitle.Foreground = Res("Brush.Danger");
                BtnInstallText.Text = InstallButtonLabel();
                SetBusy(false);
                return;
            }
            if (Window.GetWindow(this) is MainWindow mw) await mw.ExitForUpdateAsync();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            StatusTitle.Text = "Загрузка отменена";
            StatusTitle.Foreground = Res("Brush.Warn");
            StatusMessage.Text = "Скачивание прервано пользователем. Установщик не запущен; недокачанный временный файл удалён. Полностью проверенный файл мог остаться в локальном кэше.";
            StatusMessage.Foreground = Res("Brush.TextSoft");
            ProgressPanel.Visibility = Visibility.Collapsed;
            ReleaseCard.Visibility = Visibility.Visible;
            BtnInstallText.Text = InstallButtonLabel();
            ShowFeedback("Отмена выполнена. Можно снова нажать кнопку установки или закрыть раздел.", "Brush.Muted");
            _host.Log.Info("ОБНОВЛЕНИЯ", $"Загрузка {(_info?.LatestVersion ?? "")} отменена пользователем; установщик не запускался.");
        }
        catch (Exception ex)
        {
            StatusTitle.Text = "Обновление не установлено";
            StatusTitle.Foreground = Res("Brush.Danger");
            StatusMessage.Text = ex.Message;
            StatusMessage.Foreground = Res("Brush.TextSoft");
            ShowFeedback("Проверка не пройдена — установщик не запущен. Можно повторить загрузку.", "Brush.Danger");
            ProgressPanel.Visibility = Visibility.Collapsed;
            ReleaseCard.Visibility = Visibility.Visible;
            BtnInstallText.Text = InstallButtonLabel();
            _host.Log.Error("ОБНОВЛЕНИЯ", "Ошибка загрузки обновления: " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_downloadCts, cts)) _downloadCts = null;
            cts.Dispose();
            BtnCancel.Visibility = Visibility.Collapsed;
            BtnCancelText.Text = "Отменить загрузку";
            SetBusy(false);
        }
    }

    private string InstallButtonLabel() => _info?.IsRollback == true
        ? $"Установить {_info.LatestVersion} · {_info.InstallerSize / 1048576.0:0.0} МБ"
        : $"Скачать и установить · {(_info?.InstallerSize ?? 0) / 1048576.0:0.0} МБ";

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCts is null || _downloadCts.IsCancellationRequested) return;
        _downloadCts.Cancel();
        BtnCancel.IsEnabled = false;
        BtnCancelText.Text = "Отменяю…";
        ProgressText.Text = "Отменяю загрузку и удаляю временный файл…";
        StatusTitle.Text = "Отмена загрузки…";
        StatusTitle.Foreground = Res("Brush.Warn");
    }
}
