namespace ZapretControl.Services;

/// <summary>Language switch and shell strings (3.18). Page bodies, dynamic messages, dialogs, tray and Wiki are
/// translated offline by UiTranslator; missing keys safely keep the original Russian text.</summary>
public static class Localizer
{
    public static string Language { get; private set; } = "ru";
    public static void Use(string? language) => Language = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
    public static bool IsEnglish => Language == "en";

    private static readonly Dictionary<string, string> Ru = new()
    {
        ["app.title"]="Zapret Control Panel", ["lang.tip"]="Переключить язык интерфейса: русский / English. Работает без перезапуска и без интернета.", ["lang.restart"]="Язык интерфейса переключён. Пользовательские данные и имена профилей не переводятся.",
        ["mode.games"]="Игры", ["mode.video"]="Видео", ["mode.minimum"]="Минимум", ["modes.unassigned"]="Не назначен", ["modes.unavailable"]="Недоступно: {0}",
        ["modes.assigned"]="Режим «{0}» назначен: {1}.", ["modes.cleared"]="Назначение режима «{0}» удалено.", ["modes.running"]="Режим «{0}»: стратегия уже активна.", ["modes.started"]="Режим «{0}»: запущена стратегия {1}.", ["modes.failed"]="Не удалось запустить режим: {0}", ["modes.needActive"]="Сначала выберите активную стратегию в разделе «Стратегии».", ["modes.noSource"]="Установленное ядро активной стратегии не найдено.", ["modes.nothingToClear"]="В этом режиме назначение уже пусто.",
        ["events.showAll"]="Показать все ({0})", ["events.collapse"]="Свернуть до двух", ["events.showTip"]="Показать все последние события автоматики", ["events.collapseTip"]="Оставить видимыми только два последних события",
        ["nav.overview"]="Обзор", ["nav.strategies"]="Стратегии", ["nav.lists"]="Списки сайтов", ["nav.autotune"]="Автоподбор", ["nav.telegram"]="Telegram-прокси", ["nav.networks"]="Профили сети", ["nav.history"]="История", ["nav.dns"]="DNS и сеть", ["nav.journal"]="Журнал", ["nav.updates"]="Обновления", ["nav.diagnostics"]="Диагностика", ["nav.settings"]="Настройки", ["nav.about"]="О приложении",
        ["status.working"]="Обход работает", ["status.external"]="Обход вне службы", ["status.stopped"]="Обход остановлен", ["status.pausedUntil"]="Пауза до {0}", ["status.pausedReboot"]="Пауза до перезагрузки Windows", ["status.autoOn"]="Автозапуск службы включён", ["status.autoOutside"]="Автозапуск вне службы", ["status.autoPaused"]="Автозапуск сохранён · пауза", ["status.autoStopped"]="Автозапуск настроен · обход выключен", ["status.autoOff"]="Автозапуск службы выключен", ["status.admin"]="СИСТЕМНЫЕ ПРАВА", ["status.notAdmin"]="БЕЗ ПРАВ АДМИНИСТРАТОРА", ["status.activeService"]="Обход активен · служба Windows", ["engine.line"]="Ядро: Zapret {0} · Classic {1}", ["tip.accent"]="Сменить цвет интерфейса · сейчас: {0}",
        ["overview"]="ОБЗОР", ["strategies"]="СТРАТЕГИИ", ["autotune"]="АВТОПОДБОР", ["lists"]="СПИСКИ САЙТОВ", ["telegram"]="TELEGRAM-ПРОКСИ", ["networks"]="СЕТЕВЫЕ ПРОФИЛИ", ["history"]="ИСТОРИЯ СОЕДИНЕНИЯ", ["dns"]="DNS И СЕТЬ", ["journal"]="ЖУРНАЛ", ["updates"]="ОБНОВЛЕНИЯ", ["diagnostics"]="ДИАГНОСТИКА", ["settings"]="НАСТРОЙКИ", ["about"]="О ПРИЛОЖЕНИИ",
    };
    private static readonly Dictionary<string, string> En = new()
    {
        ["app.title"]="Zapret Control Panel", ["lang.tip"]="Switch interface language: English / Russian. Works without restarting or internet access.", ["lang.restart"]="Interface language switched. User data and profile names are kept unchanged.",
        ["mode.games"]="Games", ["mode.video"]="Video", ["mode.minimum"]="Minimum", ["modes.unassigned"]="Not assigned", ["modes.unavailable"]="Unavailable: {0}",
        ["modes.assigned"]="Mode “{0}” is assigned to {1}.", ["modes.cleared"]="The “{0}” mode assignment was removed.", ["modes.running"]="Mode “{0}”: this strategy is already active.", ["modes.started"]="Mode “{0}”: started {1}.", ["modes.failed"]="Could not start the mode: {0}", ["modes.needActive"]="First select an active strategy on the Strategies page.", ["modes.noSource"]="The installed engine for the active strategy was not found.", ["modes.nothingToClear"]="This mode has no assignment to remove.",
        ["events.showAll"]="Show all ({0})", ["events.collapse"]="Collapse to two", ["events.showTip"]="Show all recent automation events", ["events.collapseTip"]="Keep only the two latest events visible",
        ["nav.overview"]="Overview", ["nav.strategies"]="Strategies", ["nav.lists"]="Site lists", ["nav.autotune"]="Autotune", ["nav.telegram"]="Telegram proxy", ["nav.networks"]="Network profiles", ["nav.history"]="History", ["nav.dns"]="DNS & network", ["nav.journal"]="Log", ["nav.updates"]="Updates", ["nav.diagnostics"]="Diagnostics", ["nav.settings"]="Settings", ["nav.about"]="About",
        ["status.working"]="Bypass is running", ["status.external"]="Bypass outside the service", ["status.stopped"]="Bypass is stopped", ["status.pausedUntil"]="Paused until {0}", ["status.pausedReboot"]="Paused until Windows restarts", ["status.autoOn"]="Service autostart enabled", ["status.autoOutside"]="Autostart outside the service", ["status.autoPaused"]="Autostart kept · paused", ["status.autoStopped"]="Autostart configured · bypass off", ["status.autoOff"]="Service autostart disabled", ["status.admin"]="ADMINISTRATOR", ["status.notAdmin"]="NOT RUNNING AS ADMINISTRATOR", ["status.activeService"]="Bypass active · Windows service", ["engine.line"]="Engine: Zapret {0} · Classic {1}", ["tip.accent"]="Change interface colour · current: {0}",
        ["overview"]="OVERVIEW", ["strategies"]="STRATEGIES", ["autotune"]="AUTOTUNE", ["lists"]="SITE LISTS", ["telegram"]="TELEGRAM PROXY", ["networks"]="NETWORK PROFILES", ["history"]="CONNECTION HISTORY", ["dns"]="DNS & NETWORK", ["journal"]="LOG", ["updates"]="UPDATES", ["diagnostics"]="DIAGNOSTICS", ["settings"]="SETTINGS", ["about"]="ABOUT",
    };
    public static string T(string key, params object?[] args)
    {
        string value = (IsEnglish ? En.GetValueOrDefault(key) : null) ?? Ru.GetValueOrDefault(key) ?? key;
        return args.Length == 0 ? value : string.Format(value, args);
    }
}
