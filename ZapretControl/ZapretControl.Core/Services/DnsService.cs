using System.Text.Json;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class DnsService
{
    private readonly LogService _log;

    public DnsService(LogService log) => _log = log;

    public static readonly List<DnsPreset> Presets = new()
    {
        new()
        {
            Id = "google-cloudflare", Title = "Google + Cloudflare", Subtitle = "Основной Google DNS, резервный Cloudflare · рекомендуется",
            Servers = new() { "8.8.8.8", "1.1.1.1" },
            Templates = new()
            {
                new() { Server = "8.8.8.8", Template = "https://dns.google/dns-query" },
                new() { Server = "1.1.1.1", Template = "https://cloudflare-dns.com/dns-query" },
            }
        },
        new()
        {
            Id = "google", Title = "Google DNS", Subtitle = "8.8.8.8 и 8.8.4.4 · DNS-over-HTTPS",
            Servers = new() { "8.8.8.8", "8.8.4.4" },
            Templates = new()
            {
                new() { Server = "8.8.8.8", Template = "https://dns.google/dns-query" },
                new() { Server = "8.8.4.4", Template = "https://dns.google/dns-query" },
            }
        },
        new()
        {
            Id = "cloudflare", Title = "Cloudflare DNS", Subtitle = "1.1.1.1 и 1.0.0.1 · DNS-over-HTTPS",
            Servers = new() { "1.1.1.1", "1.0.0.1" },
            Templates = new()
            {
                new() { Server = "1.1.1.1", Template = "https://cloudflare-dns.com/dns-query" },
                new() { Server = "1.0.0.1", Template = "https://cloudflare-dns.com/dns-query" },
            }
        },
    };

    public static DnsPreset? FindPreset(string id) => Presets.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public async Task<DnsStatus> QueryStatusAsync(string? presetId = null, CancellationToken ct = default)
    {
        const string script = @"
$ErrorActionPreference='SilentlyContinue'
$adapters=@()
$virtualPattern='(?i)radmin|tailscale|vpn|wireguard|wintun|tap-|tun-|virtual|vmware|virtualbox|hyper-v|zerotier|tunnel|pseudo|loopback|wan miniport'
foreach($c in Get-NetIPConfiguration | Where-Object { $_.NetAdapter.Status -eq 'Up' -and $_.IPv4DefaultGateway -and $_.InterfaceAlias -notmatch $virtualPattern -and $_.InterfaceDescription -notmatch $virtualPattern }){
  $a=Get-NetAdapter -InterfaceIndex $c.InterfaceIndex
  $guid=$a.InterfaceGuid
  $reg=Get-ItemProperty -LiteralPath ('HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\' + $guid)
  $srv=@((Get-DnsClientServerAddress -InterfaceIndex $c.InterfaceIndex -AddressFamily IPv4).ServerAddresses)
  $adapters += [pscustomobject]@{Name=[string]$c.InterfaceAlias; Index=[int]$c.InterfaceIndex; Servers=$srv; IsStatic=(-not [string]::IsNullOrWhiteSpace([string]$reg.NameServer)); Description=[string]$c.InterfaceDescription}
}
$global=(& netsh dns show global) -join ""`n""
$mode=''
if($global -match '(?im)\b(enabled|disabled|auto)\b'){ $mode=$Matches[1].ToLower() }
[pscustomobject]@{Adapters=$adapters; DohMode=$mode} | ConvertTo-Json -Depth 6 -Compress
";
        try
        {
            var r = await ProcessRunner.RunPowerShellJsonAsync(script, 20000, ct).ConfigureAwait(false);
            if (!r.Ok) return new DnsStatus();
            using var doc = JsonDocument.Parse(r.Stdout.Trim());
            var root = doc.RootElement;
            var status = new DnsStatus();
            if (root.TryGetProperty("DohMode", out var dm)) status.DohMode = (dm.GetString() ?? "").ToLowerInvariant();
            status.DohEnabled = status.DohMode is "enabled" or "auto";
            if (root.TryGetProperty("Adapters", out var arr))
            {
                if (arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in arr.EnumerateArray()) status.Adapters.Add(ParseAdapter(a));
                }
                else if (arr.ValueKind == JsonValueKind.Object) status.Adapters.Add(ParseAdapter(arr));
            }
            status.IsManagedOnPc = status.Adapters.Count > 0 && status.Adapters.All(a => a.IsStatic) && status.DohEnabled;
            var preset = FindPreset(presetId ?? "");
            if (preset is not null)
                status.MatchesPreset = status.Adapters.Count > 0 && status.Adapters.All(a => SameServers(a.Servers, preset.Servers));
            return status;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.Warn("DNS", "Не удалось прочитать настройки DNS: " + ex.Message);
            return new DnsStatus();
        }
    }

    private static DnsAdapterStatus ParseAdapter(JsonElement a)
    {
        var s = new DnsAdapterStatus();
        if (a.TryGetProperty("Name", out var n)) s.Name = n.GetString() ?? "";
        if (a.TryGetProperty("Index", out var i)) s.Index = i.GetInt32();
        if (a.TryGetProperty("IsStatic", out var st)) s.IsStatic = st.GetBoolean();
        if (a.TryGetProperty("Description", out var d)) s.Description = d.GetString() ?? "";
        if (a.TryGetProperty("Servers", out var srv))
        {
            if (srv.ValueKind == JsonValueKind.Array) foreach (var x in srv.EnumerateArray()) if (x.GetString() is { Length: > 0 } v) s.Servers.Add(v);
            else if (srv.ValueKind == JsonValueKind.String && srv.GetString() is { Length: > 0 } one) s.Servers.Add(one);
        }
        return s;
    }

    private static bool SameServers(List<string> a, List<string> b)
        => a.Count == b.Count && new HashSet<string>(a, StringComparer.OrdinalIgnoreCase).SetEquals(b);

    public async Task<OperationResult> ApplyPresetAsync(string presetId, AppSettings settings, SettingsStore store, CancellationToken ct = default)
    {
        var preset = FindPreset(presetId) ?? throw new ArgumentException("Неизвестный DNS-профиль: " + presetId);
        var current = await QueryStatusAsync(presetId, ct).ConfigureAwait(false);
        if (current.Adapters.Count == 0) return OperationResult.Fail("Не найден активный сетевой адаптер с IPv4-шлюзом.");

        // Remember the very first configuration so "Вернуть автоматически" restores the user's network.
        settings.DnsBackup ??= new DnsBackup { DohMode = current.DohMode, Adapters = current.Adapters.Select(a => new DnsAdapterBackup { Name = a.Name, Index = a.Index, WasStatic = a.IsStatic, Servers = a.Servers.ToList() }).ToList() };
        _log.Info("DNS", $"Включаю {preset.Title} на ПК: {string.Join(", ", current.Adapters.Select(a => a.Name))}");
        foreach (var adapter in current.Adapters)
        {
            var r1 = await ProcessRunner.RunAsync("netsh.exe", new[] { "interface", "ipv4", "set", "dnsservers", "name=" + adapter.Name, "static", preset.Servers[0], "primary", "validate=no" }, 15000, null, ct).ConfigureAwait(false);
            if (!r1.Ok) return OperationResult.Fail($"Не удалось задать основной DNS для «{adapter.Name}» (код {r1.ExitCode}).");
            for (int i = 1; i < preset.Servers.Count; i++)
            {
                var r2 = await ProcessRunner.RunAsync("netsh.exe", new[] { "interface", "ipv4", "add", "dnsservers", "name=" + adapter.Name, preset.Servers[i], "index=" + (i + 1), "validate=no" }, 15000, null, ct).ConfigureAwait(false);
                if (!r2.Ok) return OperationResult.Fail($"Не удалось добавить резервный DNS для «{adapter.Name}» (код {r2.ExitCode}).");
            }
        }
        await EnableDohAsync(preset, ct).ConfigureAwait(false);
        await ProcessRunner.RunAsync("ipconfig.exe", new[] { "/flushdns" }, 10000, null, ct).ConfigureAwait(false);
        settings.DnsPreset = preset.Id;
        store.Save(settings);
        var check = await QueryStatusAsync(preset.Id, ct).ConfigureAwait(false);
        if (!check.Adapters.All(a => a.IsStatic)) return OperationResult.Fail("DNS применён не на всех активных адаптерах. Проверьте настройки сети вручную.");
        _log.Success("DNS", $"{preset.Title} включён на ПК · {string.Join("  ", preset.Servers)} · DoH: {(check.DohEnabled ? "да" : "нет")}");
        return OperationResult.Good($"DNS {preset.Title} включён на ПК.");
    }

    private async Task EnableDohAsync(DnsPreset preset, CancellationToken ct)
    {
        var global = await ProcessRunner.RunAsync("netsh.exe", new[] { "dns", "set", "global", "doh=yes" }, 10000, null, ct).ConfigureAwait(false);
        if (!global.Ok) _log.Warn("DNS", $"Не удалось включить глобальный DoH (код {global.ExitCode}); DNS по-прежнему будет работать.");
        foreach (var t in preset.Templates)
        {
            var args = new[] { "dns", "set", "encryption", "server=" + t.Server, "dohtemplate=" + t.Template, "autoupgrade=yes", "udpfallback=no" };
            var r = await ProcessRunner.RunAsync("netsh.exe", args, 10000, null, ct).ConfigureAwait(false);
            if (!r.Ok)
            {
                var add = new[] { "dns", "add", "encryption", "server=" + t.Server, "dohtemplate=" + t.Template, "autoupgrade=yes", "udpfallback=no" };
                r = await ProcessRunner.RunAsync("netsh.exe", add, 10000, null, ct).ConfigureAwait(false);
            }
            if (!r.Ok) _log.Warn("DNS", $"DoH-шаблон для {t.Server} не добавлен (код {r.ExitCode}).");
        }
    }

    public async Task<OperationResult> RestoreAutomaticAsync(AppSettings settings, SettingsStore store, CancellationToken ct = default)
    {
        var backup = settings.DnsBackup;
        var current = await QueryStatusAsync(null, ct).ConfigureAwait(false);
        if (current.Adapters.Count == 0) return OperationResult.Fail("Нет активных адаптеров для восстановления.");
        _log.Info("DNS", "Возвращаю автоматическое получение DNS (как было до включения).");
        // Operate on adapters of the network that is active now. A backup captured on another interface (for example
        // Ethernet at home vs Wi-Fi at work) must not make restore modify an absent adapter and leave this one static.
        foreach (var active in current.Adapters)
        {
            var a = backup?.Adapters.FirstOrDefault(b => b.Name.Equals(active.Name, StringComparison.OrdinalIgnoreCase))
                ?? new DnsAdapterBackup { Name = active.Name, Index = active.Index, WasStatic = false };
            if (a.WasStatic && a.Servers.Count > 0)
            {
                var r1 = await ProcessRunner.RunAsync("netsh.exe", new[] { "interface", "ipv4", "set", "dnsservers", "name=" + a.Name, "static", a.Servers[0], "primary", "validate=no" }, 15000, null, ct).ConfigureAwait(false);
                if (!r1.Ok) return OperationResult.Fail($"Не удалось вернуть DNS для «{a.Name}» (код {r1.ExitCode}).");
                for (int i = 1; i < a.Servers.Count; i++)
                    await ProcessRunner.RunAsync("netsh.exe", new[] { "interface", "ipv4", "add", "dnsservers", "name=" + a.Name, a.Servers[i], "index=" + (i + 1), "validate=no" }, 15000, null, ct).ConfigureAwait(false);
            }
            else
            {
                var r = await ProcessRunner.RunAsync("netsh.exe", new[] { "interface", "ipv4", "set", "dnsservers", "name=" + a.Name, "source=dhcp" }, 15000, null, ct).ConfigureAwait(false);
                if (!r.Ok) return OperationResult.Fail($"Не удалось вернуть DHCP для «{a.Name}» (код {r.ExitCode}).");
            }
        }
        var mode = backup?.DohMode switch { "disabled" => "no", "auto" => "auto", "enabled" => "yes", _ => null };
        if (mode is not null) await ProcessRunner.RunAsync("netsh.exe", new[] { "dns", "set", "global", "doh=" + mode }, 10000, null, ct).ConfigureAwait(false);
        await ProcessRunner.RunAsync("ipconfig.exe", new[] { "/flushdns" }, 10000, null, ct).ConfigureAwait(false);
        settings.DnsBackup = null;
        settings.DnsPreset = "";
        store.Save(settings);
        _log.Success("DNS", "DNS возвращён к автоматическим настройкам.");
        return OperationResult.Good("DNS снова получается автоматически.");
    }
}
