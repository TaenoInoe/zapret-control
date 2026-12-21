using System.Diagnostics;
using System.Text;

namespace ZapretControl.Core.Services;

public sealed class RunResult
{
    public int ExitCode { get; init; } = -1;
    public string Stdout { get; init; } = "";
    public string Stderr { get; init; } = "";
    public bool TimedOut { get; init; }
    public bool Ok => ExitCode == 0 && !TimedOut;
}

public static class ProcessRunner
{
    public static async Task<RunResult> RunAsync(
        string fileName, IEnumerable<string> args, int timeoutMs = 20000,
        IDictionary<string, string?>? environment = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        if (environment is not null)
            foreach (var kv in environment) psi.Environment[kv.Key] = kv.Value;
        try
        {
            using var p = new Process { StartInfo = psi };
            p.Start();
            try { p.StandardInput.Close(); } catch { }
            var outTask = p.StandardOutput.ReadToEndAsync(ct);
            var errTask = p.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(timeoutMs);
            var timedOut = false;
            try { await p.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { timedOut = true; try { p.Kill(true); } catch { } }
            string stdout = "", stderr = "";
            try { stdout = await outTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
            try { stderr = await errTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
            return new RunResult { ExitCode = timedOut ? -1 : p.ExitCode, Stdout = stdout, Stderr = stderr, TimedOut = timedOut };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new RunResult { ExitCode = -1, Stderr = ex.Message };
        }
    }

    public static async Task<RunResult> RunPowerShellJsonAsync(string script, int timeoutMs = 20000, CancellationToken ct = default)
    {
        var wrapped = "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; $OutputEncoding=[System.Text.Encoding]::UTF8; $ProgressPreference='SilentlyContinue'; " + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(wrapped));
        return await RunAsync("powershell.exe", new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded }, timeoutMs, null, ct).ConfigureAwait(false);
    }
}
