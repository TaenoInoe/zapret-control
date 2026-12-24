using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace ZapretControl.Core.Models;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EngineKind { Classic, Modern }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AutotuneDepth { Express, Standard, Thorough }

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 11;
    public string ActiveEngineId { get; set; } = "classic-1.9.9d";
    public string ActiveStrategy { get; set; } = "general (AUTO-BEST-2).bat";
    public bool ServiceAutoStart { get; set; } = true;
    public bool StartWithWindows { get; set; } = true;
    public bool StartMinimized { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool MinimizeToTray { get; set; } = false;
    public bool CheckEngineUpdates { get; set; } = true;
    public string DnsPreset { get; set; } = "google-cloudflare";
    public string AccentColor { get; set; } = "#C9F76B";
    public DnsBackup? DnsBackup { get; set; }
    public List<ProbeTarget> Targets { get; set; } = DefaultTargets.Create();
    public bool AutotuneGenerateVariants { get; set; } = true;
    public AutotuneDepth AutotuneDepth { get; set; } = AutotuneDepth.Standard;
    public bool AutotuneBothEngines { get; set; } = true;
    public DateTime? LastDiagnosticsUtc { get; set; }
    /// <summary>Public GitHub repository for signed app updates, format owner/repo. Read anonymously unless the user supplies a token.</summary>
    public const string DefaultUpdateRepo = "TaenoInoe/zapret-control-panel";
    public const string LegacyPrivateUpdateRepo = "TaenoInoe/zapret-control-updates";
    /// <summary>Former public slug before the 3.19 brand rename. GitHub redirects it; settings migrate to the canonical name.</summary>
    public const string FormerPublicUpdateRepo = "TaenoInoe/zapret-control";
    public string UpdateRepo { get; set; } = DefaultUpdateRepo;
    public bool CheckAppUpdates { get; set; } = true;
    public bool IncludePrereleaseUpdates { get; set; } = false;
    public DateTime? LastAppUpdateCheckUtc { get; set; }
    /// <summary>Optional availability watchdog. Off by default; checks only while the desktop app is running.</summary>
    public bool WatchdogEnabled { get; set; } = false;
    public int WatchdogIntervalMinutes { get; set; } = 5;
    public int WatchdogFailureThreshold { get; set; } = 2;
    public int WatchdogMinScorePercent { get; set; } = 60;
    public string WatchdogGoodEngineId { get; set; } = "";
    public string WatchdogGoodStrategy { get; set; } = "";
    public DateTime? WatchdogGoodSinceUtc { get; set; }
    public DateTime? LastWatchdogCheckUtc { get; set; }
    public string LastWatchdogResult { get; set; } = "";
    /// <summary>Persistent bypass pause. Timed pause stores an absolute UTC deadline; reboot pause is bound to the current Windows boot.</summary>
    public DateTime? BypassPauseUntilUtc { get; set; }
    public bool BypassPausedUntilReboot { get; set; }
    public string BypassPauseBootId { get; set; } = "";
    public bool BypassPauseWindowsTaskScheduled { get; set; }
    /// <summary>Optional Telegram proxy watchdog. Opt-in; disabled automatically after an intentional Stop or repeated crash loop.</summary>
    public bool TgProxyWatchdogEnabled { get; set; }
    public string LastTgProxyWatchdogResult { get; set; } = "";
    public DateTime? LastTgProxyWatchdogUtc { get; set; }
    /// <summary>Optional network-bound presets. Automatic switching is opt-in; an unknown network never changes anything.</summary>
    public bool NetworkProfilesEnabled { get; set; }
    public List<NetworkProfile> NetworkProfiles { get; set; } = new();
    public string LastNetworkProfileResult { get; set; } = "";
    public DateTime? LastNetworkProfileUtc { get; set; }
    /// <summary>Local connection-quality history. No telemetry: JSONL files stay in %APPDATA%\Zapret\control\history.</summary>
    public bool QualityHistoryEnabled { get; set; } = true;
    public int QualityHistoryIntervalMinutes { get; set; } = 5;
    /// <summary>Shell language: ru (default) or en. Page bodies are localised in stages.</summary>
    public string UiLanguage { get; set; } = "ru";
    /// <summary>Named one-click strategy shortcuts. Empty/unassigned by default; no hidden strategy or network changes.</summary>
    public List<QuickMode> QuickModes { get; set; } = new();
    public bool FirstRunCompleted { get; set; }
}

public sealed class QuickMode
{
    /// <summary>games | video | minimum</summary>
    public string Slot { get; set; } = "";
    public string EngineId { get; set; } = "";
    public string StrategyFileName { get; set; } = "";
    public DateTime? LastUsedUtc { get; set; }
}

public sealed class NetworkProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>Opaque SHA-256 fingerprint of the Windows network profile and default gateway MAC/IP.</summary>
    public string NetworkKey { get; set; } = "";
    public string NetworkLabel { get; set; } = "";
    public string AdapterLabel { get; set; } = "";
    public string EngineId { get; set; } = "";
    public string StrategyFileName { get; set; } = "";
    /// <summary>keep | preset | automatic</summary>
    public string DnsMode { get; set; } = "keep";
    public string DnsPresetId { get; set; } = "";
    /// <summary>keep | start | stop</summary>
    public string TelegramMode { get; set; } = "keep";
    public bool Enabled { get; set; } = true;
    public DateTime? LastAppliedUtc { get; set; }
    public string LastResult { get; set; } = "";
}

public sealed class DnsBackup
{
    public string? DohMode { get; set; }
    public List<DnsAdapterBackup> Adapters { get; set; } = new();
}

public sealed class DnsAdapterBackup
{
    public string Name { get; set; } = "";
    public int Index { get; set; }
    public bool WasStatic { get; set; }
    public List<string> Servers { get; set; } = new();
}

public sealed class ProbeTarget : ObservableObject
{
    private bool _enabled = true;
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string Group { get; set; } = "";
    public int Weight { get; set; } = 1;
    public bool IsCustom { get; set; }
    public bool IsEnabled { get => _enabled; set => Set(ref _enabled, value); }

    [JsonIgnore] public string WeightLabel => $"×{Weight}";
    [JsonIgnore] public string Host => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host : Url;
}

public static class DefaultTargets
{
    public static List<ProbeTarget> Create() => new()
    {
        new ProbeTarget { Id = "youtube", Title = "YouTube", Url = "https://www.youtube.com", Group = "YouTube", Weight = 2 },
        new ProbeTarget { Id = "youtu.be", Title = "Короткие ссылки", Url = "https://youtu.be", Group = "YouTube", Weight = 1 },
        new ProbeTarget { Id = "ytimg", Title = "Превью и изображения", Url = "https://i.ytimg.com", Group = "YouTube", Weight = 1 },
        new ProbeTarget { Id = "googlevideo", Title = "Видео CDN", Url = "https://redirector.googlevideo.com", Group = "YouTube", Weight = 1 },
        new ProbeTarget { Id = "discord", Title = "Discord", Url = "https://discord.com", Group = "Discord", Weight = 2 },
        new ProbeTarget { Id = "gateway", Title = "Голосовой шлюз", Url = "https://gateway.discord.gg", Group = "Discord", Weight = 1 },
        new ProbeTarget { Id = "discordcdn", Title = "Медиа и вложения", Url = "https://cdn.discordapp.com", Group = "Discord", Weight = 1 },
    };
}

public sealed class EngineInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Tagline { get; set; } = "";
    public EngineKind Kind { get; set; }
    public string RootPath { get; set; } = "";
    public string ExecutableName { get; set; } = "";
    public bool IsAvailable { get; set; }
    public int StrategyCount { get; set; }
    [JsonIgnore] public string ExecutablePath => Path.Combine(RootPath, "bin", ExecutableName);
    [JsonIgnore] public string DisplayVersion => $"{Name} {Version}";
}

public sealed class StrategyDescriptor : ObservableObject
{
    private bool _isActive;
    public string EngineId { get; set; } = "";
    public string EngineName { get; set; } = "";
    public string EngineVersion { get; set; } = "";
    public EngineKind Kind { get; set; }
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    public int ProfileCount { get; set; }
    public bool IsCustom { get; set; }
    public bool IsActive { get => _isActive; set { if (Set(ref _isActive, value)) OnPropertyChanged(nameof(StatusText)); } }
    [JsonIgnore] public string StatusText => IsActive ? "Активна" : "";
    [JsonIgnore] public string Key => $"{EngineId}|{FileName}";
    [JsonIgnore] public string Summary => $"{EngineName} {EngineVersion}  ·  {ProfileCount} {(ProfileCount % 10 == 1 && ProfileCount % 100 != 11 ? "профиль" : "профилей")}";
    public override string ToString() => string.IsNullOrWhiteSpace(DisplayName) ? FileName : DisplayName;
}

public sealed class ProbeOutcome
{
    public string TargetId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public int Weight { get; set; }
    public bool Ok { get; set; }
    public int? HttpStatus { get; set; }
    public int LatencyMs { get; set; }
    public string Stage { get; set; } = "";
    public string Detail { get; set; } = "";
    public string ShortStatus => Ok ? $"{LatencyMs} мс" : (Stage == "TLS" ? "TLS" : Stage == "DNS" ? "DNS" : "нет ответа");
}

public sealed class TargetTestResult : ObservableObject
{
    private bool _ok;
    private string _status = "Проверка…";
    private string _latency = "";
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string Group { get; set; } = "";
    public bool Ok { get => _ok; set { if (Set(ref _ok, value)) { OnPropertyChanged(nameof(IsFailed)); OnPropertyChanged(nameof(IsPending)); } } }
    public bool IsFailed => !_ok && !IsPending;
    public bool IsPending { get; set; } = true;
    public string Status { get => _status; set => Set(ref _status, value); }
    public string Latency { get => _latency; set => Set(ref _latency, value); }
    public string Detail { get; set; } = "";
}

public sealed class DiagnosticsReport
{
    public DateTime TimeLocal { get; set; } = DateTime.Now;
    public List<ProbeOutcome> Outcomes { get; set; } = new();
    public int Score { get; set; }
    public int MaxScore { get; set; }
    public double LatencyMs { get; set; }
    public string Verdict { get; set; } = "";
}

public sealed class DnsPreset
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public List<string> Servers { get; set; } = new();
    public List<DnsServerTemplate> Templates { get; set; } = new();
    public override string ToString() => string.IsNullOrWhiteSpace(Title) ? Id : Title;
}

public sealed class DnsServerTemplate
{
    public string Server { get; set; } = "";
    public string Template { get; set; } = "";
}

public sealed class DnsAdapterStatus
{
    public string Name { get; set; } = "";
    public int Index { get; set; }
    public List<string> Servers { get; set; } = new();
    public bool IsStatic { get; set; }
    public string Description { get; set; } = "";
    public string SourceLabel => IsStatic ? "Настроен на ПК" : "Получен от роутера · DHCP";
    public string ServersText => Servers.Count == 0 ? "—" : string.Join("  ·  ", Servers);
}

public sealed class DnsStatus
{
    public List<DnsAdapterStatus> Adapters { get; set; } = new();
    public bool DohEnabled { get; set; }
    public string DohMode { get; set; } = "";
    public bool IsManagedOnPc { get; set; }
    public bool MatchesPreset { get; set; }
    public string ActiveServersText => Adapters.Count == 0 ? "Нет активных адаптеров" : string.Join("  ·  ", Adapters[0].Servers);
}

public sealed class AutotuneRequest
{
    public List<string> EngineIds { get; set; } = new();
    public List<ProbeTarget> Targets { get; set; } = new();
    public AutotuneDepth Depth { get; set; } = AutotuneDepth.Standard;
    public bool GenerateVariants { get; set; } = true;
    public int TimeoutMs { get; set; } = 3000;
    public int BudgetSeconds { get; set; } = 480;
    public AutotuneDepthOptions Options => AutotuneDepthOptions.For(Depth);
}

public sealed class AutotuneDepthOptions
{
    public int Finalists { get; init; }
    public int FinalistPasses { get; init; }
    public int VariantPasses { get; init; }
    public int MaxVariantsRound1 { get; init; }
    public int MaxVariantsRound2 { get; init; }
    public int MaxRounds { get; init; }
    public string Label { get; init; } = "";
    public string Hint { get; init; } = "";
    public static AutotuneDepthOptions For(AutotuneDepth depth) => depth switch
    {
        AutotuneDepth.Express => new() { Finalists = 2, FinalistPasses = 2, VariantPasses = 1, MaxVariantsRound1 = 3, MaxVariantsRound2 = 2, MaxRounds = 1, Label = "Экспресс", Hint = "Быстрый отсев, 2 финалиста" },
        AutotuneDepth.Thorough => new() { Finalists = 5, FinalistPasses = 4, VariantPasses = 2, MaxVariantsRound1 = 6, MaxVariantsRound2 = 4, MaxRounds = 2, Label = "Тщательно", Hint = "5 финалистов, 4 прохода, 2 раунда" },
        _ => new() { Finalists = 4, FinalistPasses = 3, VariantPasses = 2, MaxVariantsRound1 = 6, MaxVariantsRound2 = 4, MaxRounds = 2, Label = "Стандарт", Hint = "4 финалиста, 3 прохода, 2 раунда" },
    };
}

public sealed class CandidateResult : ObservableObject
{
    private double _score;
    private double _medianScore;
    private string _status = "Ожидает";
    private string _details = "";
    private double _latencyMs;
    private int _runs;
    public string Key { get; set; } = "";
    public string EngineId { get; set; } = "";
    public string EngineLabel { get; set; } = "";
    public string StrategyFile { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool IsVariant { get; set; }
    public string VariantLabel { get; set; } = "";
    public double MaxScore { get; set; }
    public double Score { get => _score; set { if (Set(ref _score, value)) { OnPropertyChanged(nameof(Percent)); OnPropertyChanged(nameof(ScoreText)); OnPropertyChanged(nameof(PrimaryScoreText)); OnPropertyChanged(nameof(PrimaryPercent)); } } }
    public double MedianScore { get => _medianScore; set { if (Set(ref _medianScore, value)) { OnPropertyChanged(nameof(MedianPercent)); OnPropertyChanged(nameof(MedianText)); OnPropertyChanged(nameof(Percent)); OnPropertyChanged(nameof(PrimaryScoreText)); OnPropertyChanged(nameof(PrimaryPercent)); } } }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string Details { get => _details; set => Set(ref _details, value); }
    public double LatencyMs { get => _latencyMs; set { if (Set(ref _latencyMs, value)) OnPropertyChanged(nameof(LatencyText)); } }
    public int Runs { get => _runs; set { if (Set(ref _runs, value)) { OnPropertyChanged(nameof(PrimaryScoreText)); OnPropertyChanged(nameof(PrimaryPercent)); } } }
    public bool LaunchFailed { get; set; }
    public List<string> FailedTargets { get; set; } = new();
    public string ScoreText => $"{Score:0}/{MaxScore:0}";
    public string MedianText => $"{MedianScore:0}/{MaxScore:0}";
    public string LatencyText => LatencyMs > 0 ? $"{LatencyMs:0} мс" : "—";
    public double Percent => MaxScore <= 0 ? 0 : Math.Clamp((MedianScore > 0 ? MedianScore : Score) / MaxScore * 100.0, 0, 100);
    public double MedianPercent => MaxScore <= 0 ? 0 : Math.Clamp(MedianScore / MaxScore * 100.0, 0, 100);
    [JsonIgnore] public string PrimaryScoreText => Runs > 1 ? MedianText : ScoreText;
    [JsonIgnore] public double PrimaryPercent => Runs > 1 ? MedianPercent : Percent;
    [JsonIgnore] public string Subline => string.IsNullOrEmpty(VariantLabel) ? EngineLabel : $"{EngineLabel} · {VariantLabel}";
}

public enum AutotuneUpdateKind { Log, Progress, Candidate, Completed }

public sealed class AutotuneUpdate
{
    public AutotuneUpdateKind Kind { get; set; }
    public string Message { get; set; } = "";
    public string Level { get; set; } = "info";
    public string Stage { get; set; } = "";
    public string Detail { get; set; } = "";
    public int Current { get; set; }
    public int Total { get; set; }
    public double Percent { get; set; }
    public CandidateResult? Candidate { get; set; }
}

public sealed class AutotuneReport
{
    public bool Success { get; set; }
    public bool Cancelled { get; set; }
    public string Message { get; set; } = "";
    public StrategyDescriptor? Winner { get; set; }
    public List<CandidateResult> Results { get; set; } = new();
    public bool Activated { get; set; }
    public int VariantsBuilt { get; set; }
    public DateTime Started { get; set; }
    public DateTime Finished { get; set; }
    public string Summary => Winner is null ? Message : $"{Winner.DisplayName} · {Winner.EngineName} {Winner.EngineVersion}";
}

public sealed class OperationResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public static OperationResult Good(string message = "") => new() { Ok = true, Message = message };
    public static OperationResult Fail(string message) => new() { Ok = false, Message = message };
}

public sealed class UpdateInfo
{
    public string InstalledTag { get; set; } = "";
    public string LatestTag { get; set; } = "";
    public bool IsNewer { get; set; }
    public string Url { get; set; } = "";
    public string PublishedAt { get; set; } = "";
    public string Message { get; set; } = "";
    public bool Ok { get; set; }
}

public sealed class AppPaths
{
    public string RoamingRoot { get; }
    public string LegacyRoot { get; }
    public string ControlDir { get; }
    public string LogsDir { get; }
    public string SettingsFile { get; }
    public string EnginesDir { get; }
    public string ClassicDir { get; }
    public string ModernDir { get; }
    public string ExePath { get; }
    public string ExeDir { get; }

    public AppPaths(string? roamingRoot = null, string? exePath = null)
    {
        RoamingRoot = roamingRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Zapret");
        LegacyRoot = RoamingRoot;
        ControlDir = Path.Combine(RoamingRoot, "control");
        LogsDir = Path.Combine(ControlDir, "logs");
        SettingsFile = Path.Combine(ControlDir, "settings.json");
        EnginesDir = Path.Combine(RoamingRoot, "engines");
        ClassicDir = Path.Combine(EnginesDir, "classic-1.9.9d");
        ModernDir = Path.Combine(EnginesDir, "modern-2.0.0");
        ExePath = exePath ?? Environment.ProcessPath ?? "";
        ExeDir = string.IsNullOrEmpty(ExePath) ? AppContext.BaseDirectory : Path.GetDirectoryName(ExePath) ?? AppContext.BaseDirectory;
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(RoamingRoot);
        Directory.CreateDirectory(ControlDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(EnginesDir);
    }
}
