using System.Globalization;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

/// <summary>One-shot per-user Task Scheduler fallback for a timed bypass pause when the desktop process is not running.
/// The task starts the installed executable in a hidden --resume-pause mode with the expected UTC deadline ticks.
/// It is only a wake-up call: BypassController revalidates settings and the deadline before starting the service.</summary>
public sealed class PauseResumeScheduler
{
    public const string TaskName = "Zapret Control - Resume Pause";
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private readonly string? _exeOverride;

    public PauseResumeScheduler(AppPaths paths, LogService log, string? exeOverride = null) { _paths = paths; _log = log; _exeOverride = exeOverride; }

    public static string BuildArgument(long deadlineUtcTicks) => "--resume-pause " + deadlineUtcTicks.ToString(CultureInfo.InvariantCulture);

    public static bool TryReadArgument(string[] args, out long deadlineUtcTicks)
    {
        deadlineUtcTicks = 0;
        if (args.Length != 2 || !string.Equals(args[0], "--resume-pause", StringComparison.OrdinalIgnoreCase)) return false;
        return long.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out deadlineUtcTicks) && deadlineUtcTicks > 0;
    }

    /// <summary>Creates or replaces the single pause task. Returns a non-throwing failure so pause can still use the GUI heartbeat.</summary>
    public OperationResult Schedule(DateTime deadlineUtc)
    {
        try
        {
            string exe = string.IsNullOrWhiteSpace(_exeOverride) ? _paths.ExePath : _exeOverride!;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return OperationResult.Fail("Не найден исполняемый файл Zapret Control Panel для планировщика.");
            var r = ProcessRunner.RunPowerShellJsonAsync(BuildRegisterScript(exe, deadlineUtc.ToUniversalTime()), 30000).GetAwaiter().GetResult();
            if (!r.Ok || !r.Stdout.Contains("ZC_RESUME_TASK_OK", StringComparison.Ordinal))
            {
                string detail = (r.Stderr + " " + r.Stdout).Replace("\r", " ").Replace("\n", " ").Trim();
                if (detail.Length > 240) detail = detail[..240];
                _log.Warn("ПАУЗА", "Не удалось зарегистрировать задание планировщика для автопродолжения без приложения: " + detail);
                return OperationResult.Fail("Планировщик Windows не принял задание автопродолжения: " + detail);
            }
            _log.Info("ПАУЗА", $"Задание Windows «{TaskName}» зарегистрировано на {deadlineUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss}. Таймер сработает даже после полного выхода из Zapret Control Panel, пока пользователь вошёл в Windows.");
            return OperationResult.Good("Автовозобновление запланировано в планировщике Windows.");
        }
        catch (Exception ex)
        {
            _log.Warn("ПАУЗА", "Ошибка регистрации задания автовозобновления: " + ex.Message);
            return OperationResult.Fail("Не удалось зарегистрировать задание автовозобновления: " + ex.Message);
        }
    }

    /// <summary>Idempotent removal after manual resume/stop or after a successful scheduled resume.</summary>
    public OperationResult Cancel()
    {
        try
        {
            var r = ProcessRunner.RunPowerShellJsonAsync(BuildUnregisterScript(), 20000).GetAwaiter().GetResult();
            bool removed = r.Stdout.Contains("ZC_RESUME_TASK_REMOVED", StringComparison.Ordinal);
            if (!r.Ok || (!removed && !r.Stdout.Contains("ZC_RESUME_TASK_ABSENT", StringComparison.Ordinal)))
            {
                string detail = (r.Stderr + " " + r.Stdout).Replace("\r", " ").Replace("\n", " ").Trim();
                if (detail.Length > 220) detail = detail[..220];
                _log.Warn("ПАУЗА", "Не удалось удалить задание автовозобновления: " + detail);
                return OperationResult.Fail(detail);
            }
            if (removed) _log.Info("ПАУЗА", "Одноразовое задание автовозобновления удалено.");
            return OperationResult.Good();
        }
        catch (Exception ex) { _log.Warn("ПАУЗА", "Ошибка удаления задания автовозобновления: " + ex.Message); return OperationResult.Fail(ex.Message); }
    }

    private static string Quote(string value) => "'" + value.Replace("'", "''") + "'";

    /// <summary>Public for regression tests: quoting, trigger time, least interaction and one-shot settings are checked without touching Task Scheduler.</summary>
    public static string BuildRegisterScript(string exePath, DateTime deadlineUtc)
    {
        string iso = deadlineUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
        string argument = BuildArgument(deadlineUtc.Ticks);
        return $$"""
$ErrorActionPreference='Stop'
$task={{Quote(TaskName)}}
$exe={{Quote(exePath)}}
$at=[DateTimeOffset]::Parse({{Quote(iso)}}, [Globalization.CultureInfo]::InvariantCulture).LocalDateTime
$user="$env:USERDOMAIN\$env:USERNAME"
$action=New-ScheduledTaskAction -Execute $exe -Argument {{Quote(argument)}}
$trigger=New-ScheduledTaskTrigger -Once -At $at
$principal=New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
$settings=New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 2) -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName $task -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description 'Zapret Control Panel - one-shot automatic resume after a timed bypass pause' -Force | Out-Null
Write-Output 'ZC_RESUME_TASK_OK'
""";
    }

    public static string BuildUnregisterScript()
    {
        return $$"""
$ErrorActionPreference='Stop'
$task={{Quote(TaskName)}}
if (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) { Unregister-ScheduledTask -TaskName $task -Confirm:$false; Write-Output 'ZC_RESUME_TASK_REMOVED' } else { Write-Output 'ZC_RESUME_TASK_ABSENT' }
""";
    }
}
