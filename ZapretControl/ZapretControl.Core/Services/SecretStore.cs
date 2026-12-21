using System.Runtime.InteropServices;
using System.Text;

namespace ZapretControl.Core.Services;

/// <summary>Stores an optional, user-supplied GitHub token for the current Windows user using DPAPI.
/// Public release checks need no token and this store never supplies a built-in credential.</summary>
public sealed class SecretStore
{
    private const int CryptProtectUiForbidden = 0x1;
    private readonly string _dir;
    private readonly LogService _log;
    public string TokenPath => Path.Combine(_dir, "github-token.dat");

    public SecretStore(string controlDir, LogService log)
    {
        _dir = Path.Combine(controlDir, "secrets");
        _log = log;
    }

    /// <summary>True when the user saved an optional personal token (DPAPI file exists).</summary>
    public bool HasStoredToken => File.Exists(TokenPath);
    /// <summary>True only when a usable, user-supplied DPAPI token is available locally.</summary>
    public bool HasToken => LoadToken().Length > 0;

    public void SaveToken(string token)
    {
        token = token.Trim();
        if (token.Length == 0) { ClearToken(); return; }
        if (token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) throw new ArgumentException("Токен не должен содержать пробелов и переводов строк.");
        Directory.CreateDirectory(_dir);
        var cipher = Protect(Encoding.UTF8.GetBytes(token));
        var tmp = TokenPath + ".tmp";
        File.WriteAllBytes(tmp, cipher);
        File.Move(tmp, TokenPath, true);
        _log.Info("ОБНОВЛЕНИЯ", "Токен GitHub сохранён локально (DPAPI, только текущий пользователь Windows).");
    }

    public string LoadToken()
    {
        try
        {
            if (File.Exists(TokenPath))
            {
                string saved = Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(TokenPath))).Trim();
                if (saved.Length > 0) return saved;
            }
        }
        catch (Exception ex)
        {
            _log.Warn("ОБНОВЛЕНИЯ", "Не удалось расшифровать сохранённый токен GitHub; публичная проверка продолжится без него: " + ex.Message);
        }
        // Public releases are read anonymously. No credential is embedded in the application.
        return "";
    }

    public void ClearToken()
    {
        try { if (File.Exists(TokenPath)) File.Delete(TokenPath); }
        catch (Exception ex) { _log.Warn("ОБНОВЛЕНИЯ", "Не удалось удалить сохранённый токен: " + ex.Message); }
    }

    private static byte[] Protect(byte[] data) => Transform(data, protect: true);
    private static byte[] Unprotect(byte[] data) => Transform(data, protect: false);

    private static byte[] Transform(byte[] data, bool protect)
    {
        var input = new DataBlob { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
        DataBlob output = default;
        try
        {
            Marshal.Copy(data, 0, input.pbData, data.Length);
            bool ok = protect
                ? CryptProtectData(ref input, "Zapret Control — GitHub update token", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var result = new byte[output.cbData];
            Marshal.Copy(output.pbData, result, 0, output.cbData);
            return result;
        }
        finally
        {
            if (input.pbData != IntPtr.Zero) Marshal.FreeHGlobal(input.pbData);
            if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DataBlob pDataIn, string? szDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
