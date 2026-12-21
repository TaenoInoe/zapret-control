using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ZapretControl.ReleaseTool;

/// <summary>Offline release-signing helper. The private key never leaves the maintainer's machine.</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length < 1) { Usage(); return 2; }
            switch (args[0].ToLowerInvariant())
            {
                case "keygen": return KeyGen(args);
                case "sign": return Sign(args);
                case "verify": return Verify(args);
                default: Usage(); return 2;
            }
        }
        catch (Exception ex) { Console.Error.WriteLine("ERROR: " + ex.Message); return 1; }
    }

    private static int KeyGen(string[] a)
    {
        if (a.Length < 3) { Usage(); return 2; }
        string priv = Path.GetFullPath(a[1]), pub = Path.GetFullPath(a[2]);
        bool force = a.Any(x => x.Equals("--force", StringComparison.OrdinalIgnoreCase));
        if ((File.Exists(priv) || File.Exists(pub)) && !force) { Console.Error.WriteLine("Key files already exist. Use --force only if you intend to replace the signing key."); return 1; }
        Directory.CreateDirectory(Path.GetDirectoryName(priv)!);
        Directory.CreateDirectory(Path.GetDirectoryName(pub)!);
        using var rsa = RSA.Create(3072);
        File.WriteAllText(priv, rsa.ExportPkcs8PrivateKeyPem(), new UTF8Encoding(false));
        File.WriteAllText(pub, rsa.ExportSubjectPublicKeyInfoPem(), new UTF8Encoding(false));
        Console.WriteLine("Generated RSA-3072 keypair. BACK UP THE PRIVATE KEY OFFLINE; do not put it in the repository or installer.");
        return 0;
    }

    private static int Sign(string[] a)
    {
        if (a.Length < 4) { Usage(); return 2; }
        string privPath = Path.GetFullPath(a[1]), payloadPath = Path.GetFullPath(a[2]), outPath = Path.GetFullPath(a[3]);
        using var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(privPath));
        byte[] payload = File.ReadAllBytes(payloadPath);
        byte[] signature = rsa.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        var envelope = new SignedEnvelope { Schema = 1, Payload = Convert.ToBase64String(payload), Signature = Convert.ToBase64String(signature) };
        File.WriteAllText(outPath, JsonSerializer.Serialize(envelope), new UTF8Encoding(false));
        Console.WriteLine($"Signed {payload.Length} manifest bytes -> {outPath}");
        return 0;
    }

    private static int Verify(string[] a)
    {
        if (a.Length < 3) { Usage(); return 2; }
        using var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(a[1]));
        var env = JsonSerializer.Deserialize<SignedEnvelope>(File.ReadAllText(a[2]), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (env is null) throw new InvalidDataException("Empty envelope");
        var payload = Convert.FromBase64String(env.Payload);
        var sig = Convert.FromBase64String(env.Signature);
        bool ok = rsa.VerifyData(payload, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        Console.WriteLine(ok ? "SIGNATURE OK" : "SIGNATURE INVALID");
        Console.WriteLine(Encoding.UTF8.GetString(payload));
        return ok ? 0 : 1;
    }

    private static void Usage() => Console.Error.WriteLine("Usage: keygen <private.pem> <public.pem> [--force] | sign <private.pem> <payload.json> <envelope.json> | verify <public.pem> <envelope.json>");

    private sealed class SignedEnvelope
    {
        public int Schema { get; set; }
        public string Payload { get; set; } = "";
        public string Signature { get; set; } = "";
    }
}
