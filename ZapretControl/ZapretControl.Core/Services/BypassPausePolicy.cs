using System.Globalization;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public enum BypassPauseMode { None, Timed, UntilReboot }

public sealed class BypassPauseInfo
{
    public BypassPauseMode Mode { get; set; }
    public bool IsActive { get; set; }
    public bool IsExpired { get; set; }
    public DateTime? ResumeAtUtc { get; set; }
    public bool WindowsTaskScheduled { get; set; }
    public string ResumeAtLocalLabel => ResumeAtUtc.HasValue ? ResumeAtUtc.Value.ToLocalTime().ToString("HH:mm") : "";
}

/// <summary>Pure rules for the persistent bypass pause. Timed pauses survive app restarts; a reboot pause
/// expires when the Windows boot identifier changes. No timer runs inside an exited application.</summary>
public static class BypassPausePolicy
{
    public static string BootId(DateTime utcNow, long uptimeMilliseconds)
    {
        var boot = utcNow.AddMilliseconds(-Math.Max(0, uptimeMilliseconds));
        // Small clock adjustments between processes must not look like a reboot: round to the nearest minute.
        long unit = TimeSpan.TicksPerMinute;
        long rounded = ((boot.Ticks + unit / 2) / unit) * unit;
        return rounded.ToString("x16", CultureInfo.InvariantCulture);
    }

    public static string CurrentBootId() => BootId(DateTime.UtcNow, Environment.TickCount64);

    public static BypassPauseInfo Evaluate(AppSettings settings, DateTime utcNow, string currentBootId)
    {
        if (settings.BypassPausedUntilReboot)
        {
            bool sameBoot = string.Equals(settings.BypassPauseBootId, currentBootId, StringComparison.Ordinal);
            return new BypassPauseInfo { Mode = BypassPauseMode.UntilReboot, IsActive = sameBoot, IsExpired = !sameBoot };
        }
        if (settings.BypassPauseUntilUtc is DateTime until)
        {
            return new BypassPauseInfo { Mode = BypassPauseMode.Timed, IsActive = until > utcNow, IsExpired = until <= utcNow, ResumeAtUtc = until, WindowsTaskScheduled = settings.BypassPauseWindowsTaskScheduled };
        }
        return new BypassPauseInfo();
    }

    public static BypassPauseInfo Evaluate(AppSettings settings, DateTime utcNow, long uptimeMilliseconds)
        => Evaluate(settings, utcNow, BootId(utcNow, uptimeMilliseconds));

    public static void Clear(AppSettings settings)
    {
        settings.BypassPauseUntilUtc = null;
        settings.BypassPausedUntilReboot = false;
        settings.BypassPauseBootId = "";
        settings.BypassPauseWindowsTaskScheduled = false;
    }
}
