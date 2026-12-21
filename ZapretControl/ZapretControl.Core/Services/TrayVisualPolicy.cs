namespace ZapretControl.Core.Services;

public enum TrayVisualState { Stopped, Running, Attention }

/// <summary>Pure selection of the tray icon variant from service health and optional watchdog alert.</summary>
public static class TrayVisualPolicy
{
    public static TrayVisualState Resolve(bool bypassRunning, bool serviceRunning, bool watchdogAlert)
    {
        if (!bypassRunning) return TrayVisualState.Stopped;
        return watchdogAlert || !serviceRunning ? TrayVisualState.Attention : TrayVisualState.Running;
    }
}
