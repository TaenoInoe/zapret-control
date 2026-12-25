using Microsoft.Win32;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

/// <summary>
/// Autostart for an elevated WPF tray application. HKCU Run cannot reliably start a
/// requireAdministrator executable at logon, so the supported mechanism is a per-user
/// Task Scheduler logon task with InteractiveToken + HighestAvailable and no execution
/// time limit. The old Run value is removed during the first successful migration.
/// </summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "ZapretControl";
    private const string LegacyValueName = "Zapret GUI";
    public const string TaskName = "Zapret Control";

    /// <summary>True when the elevated logon task is registered for this user.</summary>
    public static bool IsEnabled() => IsTaskRegistered();

    /// <summary>Tray-only launch requested by the logon task. Must never present the WPF window before initialization.</summary>
    public static bool ShouldStartHidden(bool startMinimized, IEnumerable<string> args)
        => startMinimized && args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

    /// <summary>A matching registered task without legacy Run residue needs no expensive PowerShell rewrite at each launch.
    /// Missing/mismatched task or legacy migration always goes through SetEnabled.</summary>
    public static bool NeedsRegistration(bool hasTask, bool desiredEnabled, bool hasLegacyRun)
        => hasTask != desiredEnabled || hasLegacyRun;

    public static bool IsTaskRegistered()
    {
        try
        {
            var r = ProcessRunner.RunAsync("schtasks.exe", new[] { "/Query", "/TN", TaskName }, 10000).GetAwaiter().GetResult();
            return r.Ok;
        }
        catch { return false; }
    }

    /// <summary>Legacy value is still present only until the next successful migration.</summary>
    public static bool HasLegacyRunValue()
    {
        try { using var key = Registry.CurrentUser.OpenSubKey(RunKey); return key?.GetValue(ValueName) is string s && s.Length > 0; }
        catch { return false; }
    }

    public static OperationResult SetEnabled(bool enabled, string exePath)
    {
        try
        {
            if (enabled)
            {
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                    return OperationResult.Fail("Не найден исполняемый файл Zapret Control Panel для автозапуска: " + exePath);
                var registered = ProcessRunner.RunPowerShellJsonAsync(BuildRegisterScript(exePath), 45000).GetAwaiter().GetResult();
                if (!registered.Ok || !registered.Stdout.Contains("ZC_TASK_OK", StringComparison.Ordinal))
                    return OperationResult.Fail("Не удалось зарегистрировать задачу планировщика для автозапуска. " + Clean(registered));
                RemoveLegacyRunValues();
                return OperationResult.Good("Автозапуск зарегистрирован как задача планировщика с повышенными правами.");
            }

            var unregistered = ProcessRunner.RunPowerShellJsonAsync(BuildUnregisterScript(), 30000).GetAwaiter().GetResult();
            RemoveLegacyRunValues();
            if (!unregistered.Ok || !unregistered.Stdout.Contains("ZC_TASK_REMOVED", StringComparison.Ordinal))
                return OperationResult.Fail("Не удалось удалить задачу автозапуска. " + Clean(unregistered));
            return OperationResult.Good("Автозапуск оболочки отключён, задача планировщика и устаревшая запись Run удалены.");
        }
        catch (Exception ex) { return OperationResult.Fail("Регистрация автозапуска недоступна: " + ex.Message); }
    }

    private static void RemoveLegacyRunValues()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
            // The previous PyQt application had its own value. Two autostarting GUIs are unnecessary.
            try { key.DeleteValue(LegacyValueName, false); } catch { }
            // Elevated apps are started by the scheduled task now; leaving the Run value would attempt a second launch.
            try { key.DeleteValue(ValueName, false); } catch { }
        }
        catch { }
    }

    private static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
    private static string Clean(RunResult r)
    {
        string text = (r.Stderr + " " + r.Stdout).Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length > 320 ? text[..320] : text;
    }

    /// <summary>PowerShell script used for registration; public for regression tests of quoting/settings.</summary>
    public static string BuildRegisterScript(string exePath)
    {
        return $$"""
$ErrorActionPreference='Stop'
$task={{Quote(TaskName)}}
$exe={{Quote(exePath)}}
$user="$env:USERDOMAIN\$env:USERNAME"
$action=New-ScheduledTaskAction -Execute $exe -Argument '--minimized'
$trigger=New-ScheduledTaskTrigger -AtLogOn -User $user
$principal=New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
$settings=New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
Register-ScheduledTask -TaskName $task -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description 'Zapret Control Panel - elevated tray autostart after user logon' -Force | Out-Null
Write-Output 'ZC_TASK_OK'
""";
    }

    public static string BuildUnregisterScript()
    {
        return $$"""
$ErrorActionPreference='Stop'
$task={{Quote(TaskName)}}
if (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) { Unregister-ScheduledTask -TaskName $task -Confirm:$false }
Write-Output 'ZC_TASK_REMOVED'
""";
    }
}
