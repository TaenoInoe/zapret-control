namespace ZapretControl.Core.Services;

public enum TgProxyWatchdogDecision { None, Restart, GiveUp }

/// <summary>Pure restart-loop guard for the optional Telegram proxy watchdog. At most three automatic restarts
/// within ten minutes; an external/foreign proxy is never killed or restarted. A healthy state needs no action.</summary>
public sealed class TgProxyWatchdogPolicy
{
    public const int MaxRestarts = 3;
    public static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(10);
    private readonly List<DateTime> _attempts = new();

    public int AttemptsWithinWindow(DateTime utcNow)
    {
        Prune(utcNow);
        return _attempts.Count;
    }

    public TgProxyWatchdogDecision Evaluate(bool enabled, bool healthy, bool externalInstance, DateTime utcNow)
    {
        if (!enabled || externalInstance || healthy) return TgProxyWatchdogDecision.None;
        Prune(utcNow);
        return _attempts.Count >= MaxRestarts ? TgProxyWatchdogDecision.GiveUp : TgProxyWatchdogDecision.Restart;
    }

    public void RecordRestart(DateTime utcNow)
    {
        Prune(utcNow);
        _attempts.Add(utcNow);
    }

    public void Reset() => _attempts.Clear();

    private void Prune(DateTime utcNow) => _attempts.RemoveAll(t => utcNow - t > RestartWindow);
}
