using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class ServiceState
{
    public bool Installed { get; set; }
    public int StateCode { get; set; }
    public string State { get; set; } = "Не установлена";
    public int ProcessId { get; set; }
    public int StartType { get; set; }
    public string ImagePath { get; set; } = "";
    public string StrategyTag { get; set; } = "";
    public bool IsRunning => StateCode == ServiceManager.SERVICE_RUNNING;
    public bool IsAuto => StartType == ServiceManager.SERVICE_AUTO_START;
}

/// <summary>Thin, dependency-free wrapper around the Windows Service Control Manager.</summary>
public sealed class ServiceManager
{
    public const string ServiceName = "zapret";
    public const uint SERVICE_AUTO_START = 2;
    public const uint SERVICE_DEMAND_START = 3;
    public const int SERVICE_STOPPED = 1;
    public const int SERVICE_START_PENDING = 2;
    public const int SERVICE_STOP_PENDING = 3;
    public const int SERVICE_RUNNING = 4;
    private const uint SC_MANAGER_ALL_ACCESS = 0xF003F;
    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SERVICE_ALL_ACCESS = 0xF01FF;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_STOP = 0x0020;
    private const uint SERVICE_DELETE = 0x10000;
    private const uint SERVICE_WIN32_OWN_PROCESS = 0x10;
    private const uint SERVICE_ERROR_NORMAL = 1;
    private const uint SERVICE_CONTROL_STOP = 1;
    private const uint SERVICE_CONFIG_DESCRIPTION = 1;
    private const uint SERVICE_CONFIG_FAILURE_ACTIONS = 2;
    private const int ERROR_SERVICE_EXISTS = 1073;
    private const int ERROR_SERVICE_MARKED_FOR_DELETE = 1072;
    private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;
    private const int ERROR_SERVICE_NOT_ACTIVE = 1062;
    private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;
    private const int SC_ACTION_RESTART = 1;
    private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\" + ServiceName;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public int dwServiceType;
        public int dwCurrentState;
        public int dwControlsAccepted;
        public int dwWin32ExitCode;
        public int dwServiceSpecificExitCode;
        public int dwCheckPoint;
        public int dwWaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS_PROCESS
    {
        public int dwServiceType;
        public int dwCurrentState;
        public int dwControlsAccepted;
        public int dwWin32ExitCode;
        public int dwServiceSpecificExitCode;
        public int dwCheckPoint;
        public int dwWaitHint;
        public int dwProcessId;
        public int dwServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SERVICE_DESCRIPTION
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDescription;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SC_ACTION
    {
        public int Type;
        public int Delay;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SERVICE_FAILURE_ACTIONS
    {
        public int dwResetPeriod;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpRebootMsg;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpCommand;
        public int cActions;
        public IntPtr lpsaActions;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateServiceW(IntPtr hSCManager, string lpServiceName, string? lpDisplayName, uint dwDesiredAccess,
        uint dwServiceType, uint dwStartType, uint dwErrorControl, string lpBinaryPathName, string? lpLoadOrderGroup,
        IntPtr lpdwTagId, string? lpDependencies, string? lpServiceStartName, string? lpPassword);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfigW(IntPtr hService, uint dwServiceType, uint dwStartType, uint dwErrorControl,
        string? lpBinaryPathName, string? lpLoadOrderGroup, IntPtr lpdwTagId, string? lpDependencies,
        string? lpServiceStartName, string? lpPassword, string? lpDisplayName);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfig2W(IntPtr hService, uint dwInfoLevel, IntPtr lpInfo);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatusEx(IntPtr hService, int InfoLevel, out SERVICE_STATUS_PROCESS lpBuffer, int cbBufSize, out int pcbBytesNeeded);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool StartServiceW(IntPtr hService, int dwNumServiceArgs, IntPtr lpServiceArgVectors);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(IntPtr hService);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    public static string StateCodeToText(int code) => code switch
    {
        SERVICE_STOPPED => "Остановлена", SERVICE_START_PENDING => "Запускается", SERVICE_STOP_PENDING => "Останавливается",
        SERVICE_RUNNING => "Работает", 5 => "Приостановлена", 6 => "Пауза", 7 => "Продолжается", _ => "Не установлена",
    };

    public ServiceState GetStatus()
    {
        var res = new ServiceState();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(ServiceKey);
            if (key is not null)
            {
                res.Installed = true;
                res.ImagePath = key.GetValue("ImagePath") as string ?? "";
                res.StartType = key.GetValue("Start") is int i ? i : 0;
                res.StrategyTag = key.GetValue("zapret-discord-youtube") as string ?? "";
            }
        }
        catch { }
        var mgr = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (mgr == IntPtr.Zero) return res;
        try
        {
            var svc = OpenServiceW(mgr, ServiceName, SERVICE_QUERY_STATUS);
            if (svc != IntPtr.Zero)
            {
                try
                {
                    if (QueryServiceStatusEx(svc, 0, out var st, Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _))
                    {
                        res.Installed = true;
                        res.StateCode = st.dwCurrentState;
                        res.ProcessId = st.dwProcessId;
                        res.State = StateCodeToText(st.dwCurrentState);
                    }
                }
                finally { CloseServiceHandle(svc); }
            }
            else
            {
                res.Installed = false;
                res.State = "Не установлена";
                res.StateCode = 0;
            }
        }
        finally { CloseServiceHandle(mgr); }
        return res;
    }

    public async Task<OperationResult> InstallAndStartAsync(string binaryPath, string strategyTag, bool autoStart, CancellationToken ct = default)
    {
        var install = InstallOrReconfigure(binaryPath, strategyTag, autoStart ? SERVICE_AUTO_START : SERVICE_DEMAND_START);
        if (!install.Ok) return install;
        return await StartAndWaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
    }

    public OperationResult InstallOrReconfigure(string binaryPath, string strategyTag, uint startType)
    {
        var mgr = OpenSCManagerW(null, null, SC_MANAGER_ALL_ACCESS);
        if (mgr == IntPtr.Zero) return OperationResult.Fail("Нет доступа к диспетчеру служб. Запустите приложение от имени администратора. Код " + Marshal.GetLastWin32Error());
        IntPtr svc = IntPtr.Zero;
        try
        {
            // If the old registration is still being deleted, give SCM a moment to release it.
            for (int attempt = 0; attempt < 10; attempt++)
            {
                svc = CreateServiceW(mgr, ServiceName, "Zapret Control Panel — сетевой обход", SERVICE_ALL_ACCESS, SERVICE_WIN32_OWN_PROCESS,
                    startType, SERVICE_ERROR_NORMAL, binaryPath, null, IntPtr.Zero, null, null, null);
                if (svc != IntPtr.Zero) break;
                int err = Marshal.GetLastWin32Error();
                if (err == ERROR_SERVICE_EXISTS)
                {
                    svc = OpenServiceW(mgr, ServiceName, SERVICE_ALL_ACCESS);
                    if (svc == IntPtr.Zero) return OperationResult.Fail("Не удалось открыть существующую службу zapret. Код " + Marshal.GetLastWin32Error());
                    if (!ChangeServiceConfigW(svc, 0xFFFFFFFF, startType, SERVICE_ERROR_NORMAL, binaryPath, null, IntPtr.Zero, null, null, null, null))
                        return OperationResult.Fail("Не удалось изменить параметры службы zapret. Код " + Marshal.GetLastWin32Error());
                    break;
                }
                if (err == ERROR_SERVICE_MARKED_FOR_DELETE) { Thread.Sleep(300); continue; }
                return OperationResult.Fail("Не удалось создать службу zapret. Код " + err + ". " + new System.ComponentModel.Win32Exception(err).Message);
            }
            if (svc == IntPtr.Zero) return OperationResult.Fail("Служба zapret всё ещё удаляется. Повторите через пару секунд.");

            SetDescription(svc);
            SetRecovery(svc);
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(ServiceKey, writable: true);
                key?.SetValue("zapret-discord-youtube", strategyTag);
            }
            catch { }
            return OperationResult.Good();
        }
        finally
        {
            if (svc != IntPtr.Zero) CloseServiceHandle(svc);
            CloseServiceHandle(mgr);
        }
    }

    private static void SetDescription(IntPtr svc)
    {
        var desc = new SERVICE_DESCRIPTION { lpDescription = "Zapret Control Panel — автоматический обход DPI для YouTube и Discord" };
        var ptr = Marshal.AllocHGlobal(Marshal.SizeOf<SERVICE_DESCRIPTION>());
        try { Marshal.StructureToPtr(desc, ptr, false); ChangeServiceConfig2W(svc, SERVICE_CONFIG_DESCRIPTION, ptr); }
        catch { }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    private static void SetRecovery(IntPtr svc)
    {
        var actions = new[] { new SC_ACTION { Type = SC_ACTION_RESTART, Delay = 5000 }, new SC_ACTION { Type = SC_ACTION_RESTART, Delay = 15000 }, new SC_ACTION { Type = SC_ACTION_RESTART, Delay = 60000 } };
        int sz = Marshal.SizeOf<SC_ACTION>();
        var arr = Marshal.AllocHGlobal(sz * actions.Length);
        var infoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<SERVICE_FAILURE_ACTIONS>());
        try
        {
            for (int i = 0; i < actions.Length; i++) Marshal.StructureToPtr(actions[i], IntPtr.Add(arr, i * sz), false);
            var info = new SERVICE_FAILURE_ACTIONS { dwResetPeriod = 86400, lpRebootMsg = null, lpCommand = null, cActions = actions.Length, lpsaActions = arr };
            Marshal.StructureToPtr(info, infoPtr, false);
            ChangeServiceConfig2W(svc, SERVICE_CONFIG_FAILURE_ACTIONS, infoPtr);
        }
        catch { }
        finally { Marshal.FreeHGlobal(infoPtr); Marshal.FreeHGlobal(arr); }
    }

    public async Task<OperationResult> StartAndWaitAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var mgr = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (mgr == IntPtr.Zero) return OperationResult.Fail("Нет доступа к диспетчеру служб. Код " + Marshal.GetLastWin32Error());
        try
        {
            var svc = OpenServiceW(mgr, ServiceName, SERVICE_START | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) return OperationResult.Fail("Служба zapret не установлена. Код " + Marshal.GetLastWin32Error());
            try
            {
                if (!StartServiceW(svc, 0, IntPtr.Zero))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_SERVICE_ALREADY_RUNNING)
                        return OperationResult.Fail("Windows не запустила службу zapret. Код " + err + ". " + new System.ComponentModel.Win32Exception(err).Message);
                }
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(mgr); }

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            var st = GetStatus();
            if (st.StateCode == SERVICE_RUNNING) return OperationResult.Good("Служба запущена.");
            if (st.StateCode == SERVICE_STOPPED && sw.ElapsedMilliseconds > 700)
            {
                // If winws is still alive briefly, let it settle; otherwise report the SCM failure.
                await Task.Delay(350, ct).ConfigureAwait(false);
                if (GetStatus().StateCode == SERVICE_STOPPED)
                    return OperationResult.Fail("Служба завершилась сразу после запуска. Проверьте журнал и целостность файлов ядра.");
            }
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
        var last = GetStatus();
        return last.IsRunning ? OperationResult.Good() : OperationResult.Fail($"Служба не перешла в состояние «Работает» за {timeout.TotalSeconds:0} с (сейчас: {last.State}).");
    }

    public async Task<OperationResult> StopAsync(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(9);
        var mgr = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (mgr == IntPtr.Zero) return OperationResult.Fail("Нет доступа к диспетчеру служб. Код " + Marshal.GetLastWin32Error());
        try
        {
            var svc = OpenServiceW(mgr, ServiceName, SERVICE_STOP | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                return err == ERROR_SERVICE_DOES_NOT_EXIST ? OperationResult.Good("Служба не установлена.") : OperationResult.Fail("Не удалось открыть службу. Код " + err);
            }
            try
            {
                if (!ControlService(svc, SERVICE_CONTROL_STOP, out _))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_SERVICE_NOT_ACTIVE && err != ERROR_SERVICE_DOES_NOT_EXIST)
                        return OperationResult.Fail("Не удалось остановить службу. Код " + err);
                }
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(mgr); }

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < limit)
        {
            ct.ThrowIfCancellationRequested();
            var st = GetStatus();
            if (!st.Installed || st.StateCode == SERVICE_STOPPED) return OperationResult.Good("Служба остановлена.");
            await Task.Delay(220, ct).ConfigureAwait(false);
        }
        return OperationResult.Fail("Служба не остановилась вовремя.");
    }

    public async Task<OperationResult> DeleteAsync(CancellationToken ct = default)
    {
        var stop = await StopAsync(TimeSpan.FromSeconds(6), ct).ConfigureAwait(false);
        if (!stop.Ok) return stop;
        var mgr = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (mgr == IntPtr.Zero) return OperationResult.Fail("Нет доступа к диспетчеру служб. Код " + Marshal.GetLastWin32Error());
        try
        {
            var svc = OpenServiceW(mgr, ServiceName, SERVICE_DELETE | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                return err == ERROR_SERVICE_DOES_NOT_EXIST ? OperationResult.Good() : OperationResult.Fail("Не удалось удалить службу. Код " + err);
            }
            try
            {
                if (!DeleteService(svc))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_SERVICE_MARKED_FOR_DELETE && err != ERROR_SERVICE_DOES_NOT_EXIST)
                        return OperationResult.Fail("Не удалось удалить службу. Код " + err);
                }
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(mgr); }
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(8))
        {
            ct.ThrowIfCancellationRequested();
            if (!GetStatus().Installed) return OperationResult.Good("Служба удалена.");
            await Task.Delay(250, ct).ConfigureAwait(false);
        }
        return OperationResult.Good("Служба помечена для удаления.");
    }

    public OperationResult SetStartType(bool autoStart)
    {
        var mgr = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (mgr == IntPtr.Zero) return OperationResult.Fail("Нет доступа к диспетчеру служб.");
        try
        {
            var svc = OpenServiceW(mgr, ServiceName, SERVICE_ALL_ACCESS);
            if (svc == IntPtr.Zero) return OperationResult.Fail("Служба не установлена.");
            try
            {
                if (!ChangeServiceConfigW(svc, 0xFFFFFFFF, autoStart ? SERVICE_AUTO_START : SERVICE_DEMAND_START, SERVICE_ERROR_NORMAL, null, null, IntPtr.Zero, null, null, null, null))
                    return OperationResult.Fail("Windows не позволила изменить тип запуска службы. Код " + Marshal.GetLastWin32Error());
                return OperationResult.Good();
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(mgr); }
    }

    public static bool IsEngineProcessRunning()
    {
        foreach (var name in new[] { "winws", "winws2" })
        {
            try { if (Process.GetProcessesByName(name).Length > 0) return true; } catch { }
        }
        return false;
    }

    public static List<string> RunningEngineNames()
    {
        var list = new List<string>();
        foreach (var name in new[] { "winws2", "winws" })
        {
            try { if (Process.GetProcessesByName(name).Length > 0) list.Add(name + ".exe"); } catch { }
        }
        return list;
    }

    public static void KillAllEngines()
    {
        foreach (var name in new[] { "winws2", "winws" })
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { p.Kill(true); p.WaitForExit(1500); } catch { }
                finally { p.Dispose(); }
            }
        }
    }
}
