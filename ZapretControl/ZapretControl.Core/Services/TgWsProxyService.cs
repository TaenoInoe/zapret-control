using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class TgWsProxyState
{
    public bool Installed { get; set; }
    public bool Running { get; set; }
    public bool ExternalInstanceRunning { get; set; }
    public bool Listening { get; set; }
    public bool PortBusyByOther { get; set; }
    public int[] ProcessIds { get; set; } = Array.Empty<int>();
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 1443;
    public string Secret { get; set; } = "";
    public bool ConfigOk { get; set; }
    public bool AutostartRegistered { get; set; }
    public bool TailscaleAccessEnabled { get; set; }
    public bool TailscaleRunning { get; set; }
    public string TailscaleIp { get; set; } = "";
    public string LogPath { get; set; } = "";
    public string Link { get; set; } = "";
    public string Endpoint => $"{Host}:{Port}";
    public string MaskedSecret => "dd••••••••••••";
}

/// <summary>
/// Bundled, unmodified official Flowseal tg-ws-proxy Windows x64 build (MIT).
/// Zapret Control Panel extracts it into its own portable folder, owns a generated config and starts/stops the helper process.
/// The upstream binary itself is a tray application; its own tray icon is visible while the proxy is running.
/// </summary>
public sealed class TgWsProxyService
{
    public const string ModuleVersion = "1.12.0";
    public const string UpstreamTag = "v1.12.0";
    public const string ExpectedSha256 = "859575ced24c65fadfa189bef8c75611f3f0a149633e553320434625fa84d67a";
    public const long ExpectedSize = 21843941;
    public const string ProcessName = "TgWsProxy_windows";
    public const string AutostartValueName = "ZapretControl.TgWsProxy";
    public const string TailscaleRuleName = "Zapret Control - TG WS Proxy (Tailscale)";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ResourceExe = "ZapretControl.Core.Resources.TgWsProxy_windows.exe";
    private const string ResourceLicense = "ZapretControl.Core.Resources.TgWsProxy_LICENSE.txt";
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private readonly Assembly _assembly = typeof(TgWsProxyService).Assembly;

    public TgWsProxyService(AppPaths paths, LogService log) { _paths = paths; _log = log; }

    /// <summary>Monotonic counters let the GUI watchdog distinguish a crash from its own explicit Stop/Restart commands.</summary>
    public int ManagedStartCount { get; private set; }
    public int ManagedStopCount { get; private set; }
    public bool LastManagedStopWasRestart { get; private set; }
    public bool RestartInProgress { get; private set; }

    public string InstallDir => Path.Combine(_paths.RoamingRoot, "tgws");
    public string ExePath => Path.Combine(InstallDir, "TgWsProxy_windows.exe");
    public string LicensePath => Path.Combine(InstallDir, "TgWsProxy_LICENSE.txt");
    public string DataDir => Path.Combine(InstallDir, "TgWsProxy_data");
    public string ConfigPath => Path.Combine(DataDir, "config.json");
    public string LogPath => Path.Combine(DataDir, "proxy.log");
    public string TailscaleMarkerPath => Path.Combine(InstallDir, "tailscale-access.enabled");
    public bool IsTailscaleAccessEnabled => File.Exists(TailscaleMarkerPath);

    /// <summary>Extracts embedded official binary once (or repairs it if missing/tampered) and creates isolated portable config/markers.</summary>
    public void EnsureInstalled()
    {
        Directory.CreateDirectory(InstallDir);
        bool valid = File.Exists(ExePath) && new FileInfo(ExePath).Length == ExpectedSize && string.Equals(HashFile(ExePath), ExpectedSha256, StringComparison.OrdinalIgnoreCase) && File.Exists(LicensePath);
        if (!valid)
        {
            StopManagedProcessesSync();
            _log.Info("TELEGRAM", $"Распаковка встроенного tg-ws-proxy {ModuleVersion} (Flowseal, MIT)…");
            ExtractResource(ResourceExe, ExePath, ExpectedSha256);
            ExtractResource(ResourceLicense, LicensePath, null);
            File.WriteAllText(Path.Combine(InstallDir, "SOURCE.txt"),
                $"tg-ws-proxy {UpstreamTag}\r\nSource: https://github.com/Flowseal/tg-ws-proxy\r\nLicense: MIT (see TgWsProxy_LICENSE.txt)\r\nOfficial Windows x64 asset: TgWsProxy_windows.exe\r\nSHA-256: {ExpectedSha256}\r\n", new UTF8Encoding(false));
            _log.Success("TELEGRAM", $"Встроенный tg-ws-proxy {ModuleVersion} распакован и проверен по SHA-256.");
        }
        Directory.CreateDirectory(DataDir);
        foreach (var marker in new[] { ".first_run_done_mtproto", ".ipv6_warned" })
        {
            string p = Path.Combine(DataDir, marker);
            if (!File.Exists(p)) File.WriteAllText(p, "1");
        }
        var cfg = LoadConfigRepair();
        if (IsTailscaleAccessEnabled)
        {
            // Tailscale addresses can change; refresh the scoped allow rule on every application start.
            string? ip = FindTailscaleIPv4();
            if (ip is not null && TryGetPort(cfg, out int port))
            {
                var fw = ApplyTailscaleFirewallRule(ip, port);
                if (!fw.Ok) _log.Warn("TELEGRAM", "Не удалось обновить правило брандмауэра Tailscale: " + fw.Message);
            }
        }
    }

    private void ExtractResource(string name, string target, string? expectedHash)
    {
        using var stream = _assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("Встроенный ресурс не найден: " + name);
        string tmp = target + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072))
            {
                stream.CopyTo(fs);
                fs.Flush(true);
            }
            if (expectedHash is not null && !string.Equals(HashFile(tmp), expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Встроенный tg-ws-proxy повреждён: SHA-256 не совпадает с закреплённым значением.");
            File.Move(tmp, target, true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    private JsonObject LoadConfigRepair()
    {
        Directory.CreateDirectory(DataDir);
        JsonObject? obj = null;
        if (File.Exists(ConfigPath))
        {
            try { obj = JsonNode.Parse(File.ReadAllText(ConfigPath, Encoding.UTF8)) as JsonObject; }
            catch (Exception ex)
            {
                try { File.Copy(ConfigPath, ConfigPath + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); } catch { }
                _log.Warn("TELEGRAM", "Конфиг tg-ws-proxy повреждён, создаётся новый: " + ex.Message);
            }
        }
        if (obj is null) { obj = CreateDefaultConfig(); WriteConfig(obj); return obj; }
        bool changed = false;
        if (!TryGetPort(obj, out _)) { obj["port"] = 1443; changed = true; }
        if (GetString(obj, "host").Length == 0) { obj["host"] = "127.0.0.1"; changed = true; }
        if (!IsHexSecret(GetString(obj, "secret"))) { obj["secret"] = NewSecret(); changed = true; }
        if (changed) WriteConfig(obj);
        return obj;
    }

    private static JsonObject CreateDefaultConfig() => new()
    {
        ["port"] = 1443,
        ["host"] = "127.0.0.1",
        ["secret"] = NewSecret(),
        ["dc_ip"] = new JsonArray("2:149.154.167.220", "4:149.154.167.220"),
        ["verbose"] = false,
        ["check_updates"] = false,
        ["log_max_mb"] = 5,
        ["buf_kb"] = 256,
        ["pool_size"] = 4,
        ["cfproxy"] = true,
        ["h2"] = true,
        ["cfproxy_user_domain_enabled"] = false,
        ["cfproxy_user_domain"] = new JsonArray(),
        ["cfproxy_worker_enabled"] = false,
        ["cfproxy_worker_domain"] = new JsonArray(),
        ["force_test_dc"] = false,
        ["no_secure"] = false,
        ["appearance"] = "dark",
        ["language"] = "ru",
        ["autostart"] = false,
    };

    private void WriteConfig(JsonObject obj)
    {
        Directory.CreateDirectory(DataDir);
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        string tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, obj.ToJsonString(options), new UTF8Encoding(false));
        File.Move(tmp, ConfigPath, true);
    }

    private static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    private static bool IsHexSecret(string s) => s.Length == 32 && s.All(Uri.IsHexDigit);
    private static string GetString(JsonObject o, string key)
    {
        try { return o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s ?? "" : ""; }
        catch { return ""; }
    }
    private static bool TryGetPort(JsonObject o, out int port)
    {
        port = 0;
        try
        {
            if (o["port"] is JsonValue v)
            {
                if (v.TryGetValue<int>(out port)) return port is >= 1 and <= 65535;
                if (v.TryGetValue<long>(out long l) && l is >= 1 and <= 65535) { port = (int)l; return true; }
            }
        }
        catch { }
        return false;
    }

    public TgWsProxyState GetState()
    {
        var obj = File.Exists(ConfigPath) ? LoadConfigForRead(objOnly: true) : new JsonObject();
        TryGetPort(obj, out int port); if (port == 0) port = 1443;
        string configuredHost = GetString(obj, "host"); if (configuredHost.Length == 0) configuredHost = "127.0.0.1";
        string secret = GetString(obj, "secret");
        bool tailscaleAccess = IsTailscaleAccessEnabled;
        string tailscaleIp = FindTailscaleIPv4() ?? "";
        // In Tailscale mode upstream listens on 0.0.0.0 so the desktop can keep using 127.0.0.1,
        // while the advertised mobile link uses the PC's private 100.x tailnet address.
        string advertisedHost = tailscaleAccess ? (tailscaleIp.Length > 0 ? tailscaleIp : "0.0.0.0") : (configuredHost is "0.0.0.0" or "::" ? "127.0.0.1" : configuredHost);
        string linkHost = tailscaleAccess && tailscaleIp.Length == 0 ? "" : advertisedHost;
        var pids = new List<int>(); bool external = false;
        foreach (var p in Process.GetProcessesByName(ProcessName))
        {
            try
            {
                string? path = null; try { path = p.MainModule?.FileName; } catch { }
                if (path is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(ExePath), StringComparison.OrdinalIgnoreCase)) pids.Add(p.Id);
                else external = true;
            }
            finally { p.Dispose(); }
        }
        bool listening = IsPortListening(port);
        return new TgWsProxyState
        {
            Installed = File.Exists(ExePath), Running = pids.Count > 0, ExternalInstanceRunning = external && pids.Count == 0,
            ProcessIds = pids.ToArray(), Listening = listening, PortBusyByOther = pids.Count == 0 && listening,
            Host = advertisedHost, Port = port, Secret = secret, ConfigOk = IsHexSecret(secret),
            Link = IsHexSecret(secret) && linkHost.Length > 0 ? $"tg://proxy?server={linkHost}&port={port}&secret=dd{secret}" : "",
            AutostartRegistered = IsAutostartRegistered(), LogPath = LogPath,
            TailscaleAccessEnabled = tailscaleAccess, TailscaleRunning = tailscaleIp.Length > 0, TailscaleIp = tailscaleIp,
        };
    }

    private JsonObject LoadConfigForRead(bool objOnly)
    {
        try
        {
            if (File.Exists(ConfigPath) && JsonNode.Parse(File.ReadAllText(ConfigPath, Encoding.UTF8)) is JsonObject o) return o;
        }
        catch { }
        return new JsonObject();
    }

    private static bool IsPortListening(int port)
    {
        try { return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port); }
        catch { return false; }
    }

    public OperationResult SavePort(int port)
    {
        if (port is < 1 or > 65535) return OperationResult.Fail("Порт должен быть числом от 1 до 65535.");
        try
        {
            EnsureInstalled();
            var state = GetState();
            if (port != state.Port && IsPortListening(port)) return OperationResult.Fail($"Порт {port} уже занят другим приложением. Выберите свободный порт.");
            if (state.TailscaleAccessEnabled && !state.TailscaleRunning)
                return OperationResult.Fail("Tailscale на этом ПК сейчас не активен. Запустите Tailscale, чтобы обновить правило доступа для нового порта.");
            var obj = LoadConfigRepair();
            int oldPort = state.Port;
            obj["port"] = port;
            WriteConfig(obj);
            if (state.TailscaleAccessEnabled)
            {
                var fw = ApplyTailscaleFirewallRule(state.TailscaleIp, port);
                if (!fw.Ok)
                {
                    obj["port"] = oldPort; WriteConfig(obj);
                    ApplyTailscaleFirewallRule(state.TailscaleIp, oldPort);
                    return fw;
                }
            }
            _log.Info("TELEGRAM", $"Порт локального Telegram-прокси изменён на {port}.");
            return OperationResult.Good(state.TailscaleAccessEnabled ? "Порт сохранён. Правило брандмауэра для Tailscale обновлено на новый порт." : "Порт сохранён.");
        }
        catch (Exception ex) { _log.Error("TELEGRAM", "Не удалось сохранить порт прокси: " + ex.Message); return OperationResult.Fail("Не удалось сохранить порт: " + ex.Message); }
    }

    public async Task<OperationResult> StartAsync(CancellationToken ct = default)
    {
        try
        {
            EnsureInstalled();
            var state = GetState();
            if (state.Running) return OperationResult.Good("Telegram-прокси уже работает.");
            if (state.TailscaleAccessEnabled && !state.TailscaleRunning)
                return OperationResult.Fail("Включён доступ из Tailscale, но Tailscale на ПК сейчас не запущен. Запустите Tailscale или верните режим «Только этот ПК».");
            if (state.ExternalInstanceRunning) return OperationResult.Fail("Обнаружен другой запущенный экземпляр tg-ws-proxy. Закройте его из его значка в трее, чтобы управлять встроенным модулем.");
            if (state.PortBusyByOther) return OperationResult.Fail($"Локальный порт {state.Port} уже занят другим приложением. Укажите свободный порт в настройках модуля.");
            if (!state.ConfigOk) return OperationResult.Fail("Конфигурация tg-ws-proxy некорректна. Откройте настройки модуля и сохраните порт заново.");
            _log.Info("TELEGRAM", $"Запуск встроенного tg-ws-proxy {ModuleVersion} на {state.Host}:{state.Port}…");
            Process.Start(new ProcessStartInfo
            {
                FileName = ExePath, Arguments = "--portable", WorkingDirectory = InstallDir, UseShellExecute = false,
                CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            });
            for (int i = 0; i < 64; i++)
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                var now = GetState();
                if (now.Running && now.Listening)
                {
                    ManagedStartCount++;
                    _log.Success("TELEGRAM", $"tg-ws-proxy запущен: {now.Endpoint}, PID {string.Join(",", now.ProcessIds)}. У официального EXE собственный значок в трее.");
                    return OperationResult.Good("Telegram-прокси запущен.");
                }
            }
            _log.Error("TELEGRAM", "tg-ws-proxy не открыл локальный порт за 16 секунд.");
            return OperationResult.Fail("Прокси запущен, но локальный порт так и не открылся. Откройте журнал модуля — возможно, порт или конфигурация не подошли.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _log.Error("TELEGRAM", "Ошибка запуска tg-ws-proxy: " + ex.Message); return OperationResult.Fail("Не удалось запустить tg-ws-proxy: " + ex.Message); }
    }

    /// <summary>Explicit user/tray stop. The watchdog treats it as intentional and will not undo it.</summary>
    public Task<OperationResult> StopAsync(CancellationToken ct = default)
    {
        LastManagedStopWasRestart = false;
        return StopCoreAsync(ct);
    }

    private async Task<OperationResult> StopCoreAsync(CancellationToken ct)
    {
        try
        {
            var pids = GetManagedProcessIds();
            if (pids.Length == 0) return OperationResult.Good("Telegram-прокси уже остановлен.");
            foreach (int pid in pids)
            {
                try { using var p = Process.GetProcessById(pid); if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            }
            for (int i = 0; i < 24; i++)
            {
                await Task.Delay(200, ct).ConfigureAwait(false);
                if (GetManagedProcessIds().Length == 0) break;
            }
            var state = GetState();
            if (state.Running) return OperationResult.Fail("Не удалось полностью остановить tg-ws-proxy. Попробуйте ещё раз или выйдите через его значок в трее.");
            ManagedStopCount++;
            _log.Info("TELEGRAM", "Telegram-прокси остановлен.");
            return OperationResult.Good("Telegram-прокси остановлен.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _log.Error("TELEGRAM", "Ошибка остановки tg-ws-proxy: " + ex.Message); return OperationResult.Fail("Не удалось остановить прокси: " + ex.Message); }
    }

    public async Task<OperationResult> RestartAsync(CancellationToken ct = default)
    {
        // Deliberately not the public StopAsync: a planned restart must leave the "intentional restart" marker
        // set even after StartAsync returns, until the next explicit Stop or another Restart.
        LastManagedStopWasRestart = true;
        RestartInProgress = true;
        try
        {
            var stop = await StopCoreAsync(ct).ConfigureAwait(false);
            if (!stop.Ok) return stop;
            return await StartAsync(ct).ConfigureAwait(false);
        }
        finally { RestartInProgress = false; }
    }

    /// <summary>Tailscale uses the CGNAT range 100.64.0.0/10 for node addresses.</summary>
    public static bool IsTailscaleAddress(IPAddress address)
    {
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
        byte[] b = address.GetAddressBytes();
        return b.Length == 4 && b[0] == 100 && b[1] is >= 64 and <= 127;
    }

    /// <summary>Finds the active IPv4 address of the Windows Tailscale tunnel adapter, or null when Tailscale is down.</summary>
    public static string? FindTailscaleIPv4()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                string name = ni.Name + " " + ni.Description;
                if (!name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && IsTailscaleAddress(ua.Address))
                        return ua.Address.ToString();
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Switches upstream bind address from 127.0.0.1 to 0.0.0.0 so both desktop (127.0.0.1) and tailnet clients (100.x)
    /// can connect, then adds a Windows Firewall allow rule scoped to the Tailscale IP, interface and 100.64.0.0/10 only.
    /// The caller restarts a running proxy to apply the new bind address.
    /// </summary>
    public OperationResult EnableTailscaleAccess()
    {
        try
        {
            EnsureInstalled();
            string? ip = FindTailscaleIPv4();
            if (ip is null) return OperationResult.Fail("Tailscale на этом ПК не активен. Запустите Tailscale и дождитесь подключения, затем повторите.");
            var cfg = LoadConfigRepair();
            if (!TryGetPort(cfg, out int port)) return OperationResult.Fail("Не удалось прочитать локальный порт прокси.");
            var fw = ApplyTailscaleFirewallRule(ip, port);
            if (!fw.Ok) return fw;
            try
            {
                cfg["host"] = "0.0.0.0";
                WriteConfig(cfg);
                File.WriteAllText(TailscaleMarkerPath, $"enabled=1\r\nlastAddress={ip}\r\n", new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                try { cfg["host"] = "127.0.0.1"; WriteConfig(cfg); } catch { }
                RemoveTailscaleFirewallRule();
                return OperationResult.Fail("Не удалось включить доступ из Tailscale: " + ex.Message);
            }
            _log.Success("TELEGRAM", $"Включён доступ из Tailscale: {ip}:{port}. Входящие разрешены брандмауэром только для интерфейса Tailscale и сети 100.64.0.0/10. Локальный адрес 127.0.0.1 также сохранён.");
            return OperationResult.Good($"Доступ из Tailscale включён: {ip}:{port}. Локальное подключение 127.0.0.1 также работает. Правило брандмауэра разрешает входящие только из Tailscale 100.64.0.0/10.");
        }
        catch (Exception ex) { _log.Error("TELEGRAM", "Ошибка включения доступа из Tailscale: " + ex.Message); return OperationResult.Fail("Не удалось включить доступ из Tailscale: " + ex.Message); }
    }

    /// <summary>Returns upstream to loopback-only and removes our tailnet firewall rule. The caller restarts a running proxy.</summary>
    public OperationResult DisableTailscaleAccess()
    {
        try
        {
            EnsureInstalled();
            var cfg = LoadConfigRepair();
            cfg["host"] = "127.0.0.1";
            WriteConfig(cfg);
            try { if (File.Exists(TailscaleMarkerPath)) File.Delete(TailscaleMarkerPath); } catch { }
            var removed = RemoveTailscaleFirewallRule();
            _log.Info("TELEGRAM", "Доступ из Tailscale отключён, прокси снова слушает только локальный адрес 127.0.0.1.");
            return removed.Ok ? OperationResult.Good("Доступ из Tailscale отключён. Прокси снова доступен только на этом компьютере (127.0.0.1).")
                : OperationResult.Good("Режим «Только этот ПК» включён, но правило брандмауэра удалить не удалось: " + removed.Message + " При Loopback-привязке оно не открывает порт наружу.");
        }
        catch (Exception ex) { _log.Error("TELEGRAM", "Ошибка отключения доступа из Tailscale: " + ex.Message); return OperationResult.Fail("Не удалось отключить доступ из Tailscale: " + ex.Message); }
    }

    /// <summary>Creates/replaces a tightly scoped inbound allow rule. Requires the elevated process in normal use.</summary>
    public OperationResult ApplyTailscaleFirewallRule(string ip, int port)
    {
        try
        {
            if (!IPAddress.TryParse(ip, out var addr) || !IsTailscaleAddress(addr)) return OperationResult.Fail("Некорректный адрес Tailscale: " + ip);
            if (port is < 1 or > 65535) return OperationResult.Fail("Некорректный порт правила брандмауэра.");
            static string Q(string s) => "'" + s.Replace("'", "''") + "'";
            string script = "$ErrorActionPreference='Stop'; $name=" + Q(TailscaleRuleName) + "; " +
                "Get-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue; " +
                "New-NetFirewallRule -DisplayName $name -Description " + Q("Zapret Control: in-bound Telegram MTProto proxy over Tailscale only") +
                " -Direction Inbound -Action Allow -Enabled True -Profile Any -Protocol TCP -LocalAddress " + Q(ip) +
                " -RemoteAddress '100.64.0.0/10' -LocalPort " + port + " -Program " + Q(ExePath) + " -InterfaceAlias 'Tailscale' | Out-Null; Write-Output 'ZC_FW_OK'";
            var r = ProcessRunner.RunPowerShellJsonAsync(script, 30000).GetAwaiter().GetResult();
            if (r.Ok && r.Stdout.Contains("ZC_FW_OK", StringComparison.Ordinal))
            {
                _log.Info("TELEGRAM", $"Правило брандмауэра '{TailscaleRuleName}' настроено: TCP {port}, локальный адрес {ip}, только интерфейс Tailscale, удалённые адреса 100.64.0.0/10.");
                return OperationResult.Good();
            }
            string err = (r.Stderr + " " + r.Stdout).Replace("\r", " ").Replace("\n", " ").Trim();
            if (err.Length > 260) err = err[..260];
            _log.Warn("TELEGRAM", "Не удалось создать правило брандмауэра Tailscale: " + err);
            return OperationResult.Fail("Не удалось создать правило брандмауэра (нужны права администратора и Tailscale с интерфейсом Tailscale). " + err);
        }
        catch (Exception ex) { _log.Error("TELEGRAM", "Ошибка правила брандмауэра Tailscale: " + ex.Message); return OperationResult.Fail("Ошибка брандмауэра Tailscale: " + ex.Message); }
    }

    public OperationResult RemoveTailscaleFirewallRule()
    {
        try
        {
            static string Q(string s) => "'" + s.Replace("'", "''") + "'";
            string script = "$ErrorActionPreference='SilentlyContinue'; Get-NetFirewallRule -DisplayName " + Q(TailscaleRuleName) + " | Remove-NetFirewallRule -ErrorAction SilentlyContinue; Write-Output 'ZC_FW_REMOVED'";
            var r = ProcessRunner.RunPowerShellJsonAsync(script, 20000).GetAwaiter().GetResult();
            if (r.Ok && r.Stdout.Contains("ZC_FW_REMOVED", StringComparison.Ordinal)) return OperationResult.Good();
            return OperationResult.Fail("Не удалось удалить правило брандмауэра Tailscale: " + r.Stderr.Trim());
        }
        catch (Exception ex) { return OperationResult.Fail("Ошибка удаления правила брандмауэра: " + ex.Message); }
    }

    public OperationResult OpenInTelegram()
    {
        try
        {
            var state = GetState();
            if (state.Link.Length == 0) return OperationResult.Fail("Не удалось сформировать ссылку подключения: проверьте конфигурацию модуля.");
            Process.Start(new ProcessStartInfo { FileName = state.Link, UseShellExecute = true });
            _log.Info("TELEGRAM", $"Открыта ссылка локального MTProto-прокси {state.Endpoint} для Telegram.");
            return OperationResult.Good("Ссылка передана в Telegram.");
        }
        catch (Exception ex) { return OperationResult.Fail("Не удалось открыть Telegram по tg:// ссылке. Скопируйте ссылку и отправьте её в «Избранное» в Telegram. " + ex.Message); }
    }

    public OperationResult SetAutostart(bool enabled)
    {
        try
        {
            EnsureInstalled();
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) key.SetValue(AutostartValueName, $"\"{ExePath}\" --portable", RegistryValueKind.String);
            else key.DeleteValue(AutostartValueName, false);
            _log.Info("TELEGRAM", enabled ? "Автозапуск встроенного Telegram-прокси при входе в Windows включён." : "Автозапуск встроенного Telegram-прокси выключен.");
            return OperationResult.Good();
        }
        catch (Exception ex) { _log.Error("TELEGRAM", "Не удалось изменить автозапуск прокси: " + ex.Message); return OperationResult.Fail("Не удалось изменить автозапуск: " + ex.Message); }
    }

    public static bool IsAutostartRegistered()
    {
        try { using var key = Registry.CurrentUser.OpenSubKey(RunKey); return key?.GetValue(AutostartValueName) is string s && s.Length > 0; }
        catch { return false; }
    }

    private int[] GetManagedProcessIds()
    {
        var ids = new List<int>();
        foreach (var p in Process.GetProcessesByName(ProcessName))
        {
            try
            {
                string? path = null; try { path = p.MainModule?.FileName; } catch { }
                if (path is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(ExePath), StringComparison.OrdinalIgnoreCase)) ids.Add(p.Id);
            }
            finally { p.Dispose(); }
        }
        return ids.ToArray();
    }

    private void StopManagedProcessesSync()
    {
        foreach (int pid in GetManagedProcessIds())
        {
            try { using var p = Process.GetProcessById(pid); if (!p.HasExited) { p.Kill(true); p.WaitForExit(3000); } } catch { }
        }
    }

    private static string HashFile(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }
}
