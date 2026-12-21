namespace ZapretControl.Core.Services;

public enum WatchdogDecision { Idle, Healthy, Suspicious, Recover, Alert }

/// <summary>
/// Pure state machine behind the optional availability watchdog. A healthy check remembers the
/// current strategy as last-known-good (persistence is handled by the caller). One failed check
/// only raises suspicion; two consecutive failures either request rollback to a different
/// last-known-good strategy or a manual action alert. No automatic restart loops are possible.
/// </summary>
public sealed class AvailabilityWatchdogPolicy
{
    private readonly int _failureThreshold;
    private bool _signaled;
    public int ConsecutiveFailures { get; private set; }
    public int FailureThreshold => _failureThreshold;
    public AvailabilityWatchdogPolicy(int failureThreshold = 2)
    {
        if (failureThreshold is < 1 or > 20) throw new ArgumentOutOfRangeException(nameof(failureThreshold));
        _failureThreshold = failureThreshold;
    }

    public void Reset()
    {
        ConsecutiveFailures = 0;
        _signaled = false;
    }

    public WatchdogDecision Evaluate(bool bypassRunning, bool healthy, string? activeKey, string? lastGoodKey)
    {
        if (!bypassRunning) { Reset(); return WatchdogDecision.Idle; }
        if (healthy)
        {
            ConsecutiveFailures = 0;
            _signaled = false;
            return WatchdogDecision.Healthy;
        }
        ConsecutiveFailures++;
        if (ConsecutiveFailures < _failureThreshold) return WatchdogDecision.Suspicious;
        if (_signaled) return WatchdogDecision.Idle;
        _signaled = true;
        return !string.IsNullOrWhiteSpace(lastGoodKey) && !string.Equals(lastGoodKey, activeKey, StringComparison.OrdinalIgnoreCase)
            ? WatchdogDecision.Recover : WatchdogDecision.Alert;
    }
}
