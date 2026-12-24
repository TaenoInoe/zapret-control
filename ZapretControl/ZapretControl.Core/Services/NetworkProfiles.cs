using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class NetworkContext
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string AdapterLabel { get; set; } = "";
    public string InterfaceKind { get; set; } = "";
    public string Gateway { get; set; } = "";
    public string GatewayMac { get; set; } = "";
}

/// <summary>Stable identity for the active physical network. The key is opaque and local: Windows network profile name
/// plus default gateway MAC (or gateway IP as fallback). No SSID, IP or MAC is sent anywhere.</summary>
public static class NetworkIdentityPolicy
{
    public static string Key(string profileName, string gatewayMac, string gatewayIp)
    {
        string gateway = NormalizeMac(gatewayMac);
        if (gateway.Length == 0) gateway = (gatewayIp ?? "").Trim();
        string material = "zc-net-v1|" + (profileName ?? "").Trim().ToUpperInvariant() + "|" + gateway.ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material))).ToLowerInvariant()[..24];
    }

    public static NetworkContext Create(string profileName, string adapterLabel, string description, string interfaceType, string gatewayMac, string gatewayIp)
    {
        bool wifi = (interfaceType + " " + description).Contains("802.11", StringComparison.OrdinalIgnoreCase) || interfaceType.Contains("wi-fi", StringComparison.OrdinalIgnoreCase) || interfaceType.Contains("wireless", StringComparison.OrdinalIgnoreCase);
        string label = string.IsNullOrWhiteSpace(profileName) ? (string.IsNullOrWhiteSpace(adapterLabel) ? "Активная сеть" : adapterLabel) : profileName.Trim();
        return new NetworkContext
        {
            Key = Key(profileName, gatewayMac, gatewayIp), Label = label, AdapterLabel = string.IsNullOrWhiteSpace(adapterLabel) ? description.Trim() : adapterLabel.Trim(),
            InterfaceKind = wifi ? "Wi-Fi" : "Ethernet", Gateway = gatewayIp.Trim(), GatewayMac = NormalizeMac(gatewayMac),
        };
    }

    private static string NormalizeMac(string? value) => (value ?? "").Trim().Replace('-', ':').Replace('.', ':').ToUpperInvariant();
}

public static class NetworkProfilePolicy
{
    public static readonly string[] DnsModes = { "keep", "preset", "automatic" };
    public static readonly string[] TelegramModes = { "keep", "start", "stop" };

    public static NetworkProfile? Match(IEnumerable<NetworkProfile>? profiles, string networkKey)
    {
        if (string.IsNullOrWhiteSpace(networkKey)) return null;
        return (profiles ?? Enumerable.Empty<NetworkProfile>()).FirstOrDefault(p => p.Enabled && string.Equals(p.NetworkKey, networkKey, StringComparison.OrdinalIgnoreCase));
    }

    public static string NormalizeDnsMode(string? mode) => DnsModes.FirstOrDefault(x => x.Equals(mode, StringComparison.OrdinalIgnoreCase)) ?? "keep";
    public static string NormalizeTelegramMode(string? mode) => TelegramModes.FirstOrDefault(x => x.Equals(mode, StringComparison.OrdinalIgnoreCase)) ?? "keep";

    public static string StrategyLabel(NetworkProfile p, IEnumerable<StrategyDescriptor> strategies)
    {
        var found = strategies.FirstOrDefault(s => s.EngineId == p.EngineId && s.FileName.Equals(p.StrategyFileName, StringComparison.OrdinalIgnoreCase));
        return found?.DisplayName ?? $"{p.StrategyFileName} ({p.EngineId})";
    }
}

public sealed class NetworkContextService
{
    private readonly LogService _log;
    public NetworkContextService(LogService log) => _log = log;

    /// <summary>Read-only PowerShell/CIM query of the active physical IPv4 default route. Never changes network settings.</summary>
    public async Task<NetworkContext?> DetectAsync(CancellationToken ct = default)
    {
        const string script = @"
$ErrorActionPreference='SilentlyContinue'
$virtualPattern='(?i)radmin|tailscale|vpn|wireguard|wintun|tap-|tun-|virtual|vmware|virtualbox|hyper-v|zerotier|tunnel|pseudo|loopback|wan miniport|bluetooth'
$list=@()
$routes=Get-NetIPConfiguration | Where-Object { $_.NetAdapter.Status -eq 'Up' -and $_.IPv4DefaultGateway -and $_.InterfaceAlias -notmatch $virtualPattern -and $_.InterfaceDescription -notmatch $virtualPattern }
foreach($c in $routes){
  $a=Get-NetAdapter -InterfaceIndex $c.InterfaceIndex
  $p=Get-NetConnectionProfile -InterfaceIndex $c.InterfaceIndex -ErrorAction SilentlyContinue
  $gw=[string]$c.IPv4DefaultGateway.NextHop
  $mac=''
  if($gw){$n=Get-NetNeighbor -InterfaceIndex $c.InterfaceIndex -IPAddress $gw -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object {$_.LinkLayerAddress -and $_.LinkLayerAddress -notmatch '^00[-:]00'} | Select-Object -First 1; $mac=[string]$n.LinkLayerAddress}
  $list += [pscustomobject]@{Profile=if($p) {[string]$p.Name} else {[string]$a.Name}; Alias=[string]$a.Name; Description=[string]$a.InterfaceDescription; Media=[string]$a.PhysicalMediaType; Gateway=$gw; GatewayMac=$mac}
}
$list | ConvertTo-Json -Depth 4 -Compress
";
        try
        {
            var r = await ProcessRunner.RunPowerShellJsonAsync(script, 15000, ct).ConfigureAwait(false);
            if (!r.Ok || string.IsNullOrWhiteSpace(r.Stdout)) return null;
            using var doc = JsonDocument.Parse(r.Stdout.Trim());
            JsonElement? first = null;
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0) first = doc.RootElement[0];
            else if (doc.RootElement.ValueKind == JsonValueKind.Object) first = doc.RootElement;
            if (first is not JsonElement e) return null;
            string S(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            return NetworkIdentityPolicy.Create(S("Profile"), S("Alias"), S("Description"), S("Media"), S("GatewayMac"), S("Gateway"));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _log.Warn("СЕТЬ", "Не удалось определить активную сеть: " + ex.Message); return null; }
    }
}
