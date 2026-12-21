using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZapretControl.Core.Services;

public sealed class SignedUpdateEnvelope
{
    [JsonPropertyName("schema")] public int Schema { get; set; }
    [JsonPropertyName("payload")] public string Payload { get; set; } = "";
    [JsonPropertyName("signature")] public string Signature { get; set; } = "";
}

public sealed class UpdateManifest
{
    [JsonPropertyName("schema")] public int Schema { get; set; } = 1;
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("publishedAt")] public string PublishedAt { get; set; } = "";
    [JsonPropertyName("notes")] public string Notes { get; set; } = "";
    [JsonPropertyName("installer")] public UpdateInstallerAsset Installer { get; set; } = new();
}

public sealed class UpdateInstallerAsset
{
    [JsonPropertyName("assetName")] public string AssetName { get; set; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
}

/// <summary>Verifies app-update manifests with the RSA public key pinned into the application. The private key stays with the maintainer.</summary>
public static class UpdateSecurity
{
    public const string DefaultPublicKeyPem = """
-----BEGIN PUBLIC KEY-----
MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAw36S/X7uxACeQBLIJK+D
FQWQ553U6REQp3HmMddPZtnTq6BJ9Mrr1QdJIme8g5LxO+JDHE1DDCgcT8XxJiEZ
QQ6Y4ysov3sEmWo6e94MXb6pHgLBrRHcngrKQ1/1bjquLRYSK4eDk60N1WUeKROv
lEiC+J4aQivixSWc0ErNio5QxiyFmBEjoV3esZA834tOobTl1mP0+WHFh7Io+GeV
jYSTLituAVuQ9Y5IBBL9qoLvZ52yVbi4//P9V8Kpn7uYKvrpCUs4wPLb+tKRvsML
BCL9BqlUwUSE8CLRaCIql2qN5xYrJJqhCjvNKnkd2/D3b7aEmX4BXtGEwIrHWq8Z
x5zkYGd5E2SkyZJT6EAPpN0ub2gwmZf88Lw3XEVykqvow8o5bzg6wI4ejplU/WOL
uI/mb2IAxjlOF+E2iFsk9JSzoGRYald8Ggdt+c1Fm1//XyefXcehZcnz35fwEZEK
9W8/8AmCxg1t14uTyopcmoU3pKmHuCSBwlYrx64QhaOlAgMBAAE=
-----END PUBLIC KEY-----
""";

    public static UpdateManifest VerifyEnvelope(string envelopeJson, string? publicKeyPem = null)
    {
        var env = JsonSerializer.Deserialize<SignedUpdateEnvelope>(envelopeJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Пустой манифест обновления.");
        if (env.Schema != 1) throw new InvalidDataException("Неподдерживаемая версия формата обновления.");
        byte[] payload, signature;
        try
        {
            payload = Convert.FromBase64String(env.Payload);
            signature = Convert.FromBase64String(env.Signature);
        }
        catch (FormatException) { throw new InvalidDataException("Манифест обновления повреждён."); }
        using var rsa = RSA.Create();
        rsa.ImportFromPem(publicKeyPem ?? DefaultPublicKeyPem);
        if (!rsa.VerifyData(payload, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            throw new CryptographicException("Подпись манифеста не совпадает со встроенным ключом. Обновление отклонено.");
        var manifest = JsonSerializer.Deserialize<UpdateManifest>(payload, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Пустое содержимое манифеста.");
        Validate(manifest);
        return manifest;
    }

    private static void Validate(UpdateManifest m)
    {
        if (m.Schema != 1 || string.IsNullOrWhiteSpace(m.Version) || !SemVer.TryParse(m.Version, out _))
            throw new InvalidDataException("Манифест содержит некорректную версию.");
        if (m.Installer is null || string.IsNullOrWhiteSpace(m.Installer.AssetName) ||
            m.Installer.AssetName.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || m.Installer.AssetName.Contains("..", StringComparison.Ordinal))
            throw new InvalidDataException("Манифест содержит недопустимое имя установщика.");
        string hash = m.Installer.Sha256 ?? "";
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new InvalidDataException("Манифест содержит некорректный SHA-256.");
        if (m.Installer.Size <= 0 || m.Installer.Size > 512L * 1024 * 1024) throw new InvalidDataException("Манифест содержит недопустимый размер установщика.");
    }

    public static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}

/// <summary>Small semantic-version comparator including pre-release labels such as 3.4.0-beta.1.</summary>
public readonly struct SemVer : IComparable<SemVer>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string PreRelease { get; }
    public bool IsPreRelease => PreRelease.Length > 0;

    private SemVer(int major, int minor, int patch, string pre)
    {
        Major = major; Minor = minor; Patch = patch; PreRelease = pre;
    }

    public static bool TryParse(string? text, out SemVer version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        string pre = "";
        int dash = s.IndexOf('-');
        if (dash >= 0) { pre = s[(dash + 1)..]; s = s[..dash]; }
        var parts = s.Split('.');
        if (parts.Length is < 2 or > 3) return false;
        if (!TryInt(parts[0], out int major) || !TryInt(parts[1], out int minor)) return false;
        int patch = 0;
        if (parts.Length == 3 && !TryInt(parts[2], out patch)) return false;
        if (dash >= 0 && pre.Length == 0) return false;
        version = new SemVer(major, minor, patch, pre);
        return true;
    }

    private static bool TryInt(string s, out int value)
    {
        value = 0;
        return s.Length > 0 && s.All(char.IsAsciiDigit) && int.TryParse(s, out value) && value >= 0;
    }

    public int CompareTo(SemVer other)
    {
        int c = Major.CompareTo(other.Major); if (c != 0) return c;
        c = Minor.CompareTo(other.Minor); if (c != 0) return c;
        c = Patch.CompareTo(other.Patch); if (c != 0) return c;
        if (!IsPreRelease && !other.IsPreRelease) return 0;
        if (!IsPreRelease) return 1;
        if (!other.IsPreRelease) return -1;
        var a = PreRelease.Split('.'); var b = other.PreRelease.Split('.');
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            bool an = int.TryParse(a[i], out int ai), bn = int.TryParse(b[i], out int bi);
            if (an && bn) c = ai.CompareTo(bi);
            else if (an) c = -1;
            else if (bn) c = 1;
            else c = string.Compare(a[i], b[i], StringComparison.Ordinal);
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }

    public static bool TryCompare(string? a, string? b, out int result)
    {
        result = 0;
        if (!TryParse(a, out var va) || !TryParse(b, out var vb)) return false;
        result = va.CompareTo(vb);
        return true;
    }
}
