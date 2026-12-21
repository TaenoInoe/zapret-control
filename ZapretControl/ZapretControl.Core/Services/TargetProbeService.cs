using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class TargetProbeService
{
    public async Task<ProbeOutcome> ProbeAsync(ProbeTarget target, int timeoutMs, CancellationToken ct = default)
    {
        var outcome = new ProbeOutcome { TargetId = target.Id, Title = target.Title, Url = target.Url, Weight = target.Weight };
        var sw = Stopwatch.StartNew();
        try
        {
            if (!Uri.TryCreate(target.Url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            {
                outcome.Stage = "URL"; outcome.Detail = "Некорректный адрес"; return outcome;
            }
            using var handler = new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs, 500, 30000)),
                PooledConnectionLifetime = TimeSpan.Zero,
                PooledConnectionIdleTimeout = TimeSpan.Zero,
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.All,
                UseProxy = false,
                UseCookies = false,
                SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true },
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs, 500, 30000)) };
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Version = HttpVersion.Version11;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
            request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131 Safari/537.36 ZapretControl/3.0");
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/json,*/*;q=0.8");
            request.Headers.ConnectionClose = true;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(timeoutMs);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            try
            {
                if (response.Content is not null)
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                    var buf = new byte[1024];
                    await stream.ReadAsync(buf.AsMemory(0, buf.Length), timeout.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* headers already received; body read timeout still counts as reachable */ }
            catch (HttpRequestException) { }
            outcome.Ok = true;
            outcome.HttpStatus = (int)response.StatusCode;
            outcome.Stage = "HTTP";
            outcome.Detail = $"HTTP {outcome.HttpStatus}";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            outcome.Stage = "Отмена"; outcome.Detail = "Проверка отменена";
        }
        catch (OperationCanceledException)
        {
            outcome.Stage = "TCP"; outcome.Detail = "таймаут соединения";
        }
        catch (HttpRequestException ex)
        {
            var inner = ex.InnerException;
            if (inner is AuthenticationException || ex.Message.Contains("SSL", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase))
            { outcome.Stage = "TLS"; outcome.Detail = "TLS-рукопожатие не прошло"; }
            else if (inner is SocketException se)
            {
                if (se.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain)
                { outcome.Stage = "DNS"; outcome.Detail = "DNS не разрешил имя"; }
                else if (se.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
                { outcome.Stage = "TCP"; outcome.Detail = "сброс соединения (RST)"; }
                else if (se.SocketErrorCode is SocketError.TimedOut)
                { outcome.Stage = "TCP"; outcome.Detail = "таймаут соединения"; }
                else { outcome.Stage = "СЕТЬ"; outcome.Detail = se.SocketErrorCode.ToString(); }
            }
            else { outcome.Stage = "СЕТЬ"; outcome.Detail = ex.Message.Length > 80 ? ex.Message[..80] : ex.Message; }
        }
        catch (Exception ex)
        {
            outcome.Stage = "СЕТЬ"; outcome.Detail = ex.GetType().Name + ": " + (ex.Message.Length > 60 ? ex.Message[..60] : ex.Message);
        }
        finally
        {
            sw.Stop();
            outcome.LatencyMs = (int)sw.ElapsedMilliseconds;
        }
        return outcome;
    }

    public async Task<List<ProbeOutcome>> MeasureAsync(IEnumerable<ProbeTarget> targets, int timeoutMs = 4000, CancellationToken ct = default)
    {
        var tasks = targets.Where(t => t.IsEnabled).Select(t => ProbeAsync(t, timeoutMs, ct)).ToList();
        if (tasks.Count == 0) return new List<ProbeOutcome>();
        var all = await Task.WhenAll(tasks).ConfigureAwait(false);
        return all.ToList();
    }
}

public sealed class DiagnosticsService
{
    private readonly TargetProbeService _probe;
    public DiagnosticsService(TargetProbeService probe) => _probe = probe;

    public async Task<DiagnosticsReport> RunAsync(IEnumerable<ProbeTarget> targets, int timeoutMs = 5000, CancellationToken ct = default)
    {
        var outcomes = await _probe.MeasureAsync(targets, timeoutMs, ct).ConfigureAwait(false);
        int max = outcomes.Sum(o => o.Weight);
        int score = outcomes.Where(o => o.Ok).Sum(o => o.Weight);
        var okLat = outcomes.Where(o => o.Ok).Select(o => (double)o.LatencyMs).ToList();
        double pct = max == 0 ? 0 : score * 100.0 / max;
        string verdict = outcomes.Count == 0 ? "Нет выбранных целей"
            : pct >= 99.9 ? "Все проверенные сервисы доступны"
            : pct >= 65 ? "Основные сервисы работают, есть недоступные цели"
            : pct > 0 ? "Работает только часть сервисов" : "Сервисы не отвечают — проверьте обход и DNS";
        return new DiagnosticsReport
        {
            Outcomes = outcomes, Score = score, MaxScore = max, Verdict = verdict,
            LatencyMs = okLat.Count > 0 ? okLat.Average() : 0,
        };
    }
}
