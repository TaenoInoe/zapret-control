using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class DnsDiagnosticRow
{
    public string Title { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public bool Ok { get; set; }
    public int LatencyMs { get; set; }
    public string Status { get; set; } = "";
    public string Detail { get; set; } = "";
    public bool IsDoh { get; set; }
    public bool IsDot { get; set; }
}

public sealed class DnsDiagnosticReport
{
    public List<DnsDiagnosticRow> Rows { get; set; } = new();
    public string Summary { get; set; } = "";
    public string SummaryEn { get; set; } = "";
    public string Advice { get; set; } = "";
    public DateTime CheckedAtLocal { get; set; } = DateTime.Now;
    public bool AnyDohOk => Rows.Any(r => r.IsDoh && r.Ok);
}

/// <summary>Small DNS query codec used for plain UDP latency checks. Only A/IN queries are needed.</summary>
public static class DnsWireFormat
{
    public static byte[] BuildQuery(string host, ushort id)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Host is empty.", nameof(host));
        var labels = host.TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length == 0 || labels.Any(l => l.Length > 63)) throw new ArgumentException("Invalid DNS name.", nameof(host));
        using var ms = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitivesWriteUInt16(header, id);               // ID
        BinaryPrimitivesWriteUInt16(header[2..], 0x0100);     // recursion desired
        BinaryPrimitivesWriteUInt16(header[4..], 1);          // QDCOUNT
        ms.Write(header);
        foreach (var label in labels)
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            ms.WriteByte((byte)bytes.Length); ms.Write(bytes);
        }
        ms.WriteByte(0);
        ms.WriteByte(0); ms.WriteByte(1);                     // QTYPE A
        ms.WriteByte(0); ms.WriteByte(1);                     // QCLASS IN
        return ms.ToArray();
    }

    private static void BinaryPrimitivesWriteUInt16(Span<byte> target, ushort value) { target[0] = (byte)(value >> 8); target[1] = (byte)value; }
    private static ushort ReadUInt16(ReadOnlySpan<byte> source, int offset) => (ushort)((source[offset] << 8) | source[offset + 1]);

    /// <summary>Returns the DNS response code when the packet matches our query, or -1 for malformed/unrelated packets.</summary>
    public static int ResponseCode(ReadOnlySpan<byte> response, ushort id)
    {
        if (response.Length < 12) return -1;
        if (ReadUInt16(response, 0) != id) return -1;
        if ((response[2] & 0x80) == 0 || (response[2] & 0x78) != 0) return -1; // QR response, opcode QUERY
        if (ReadUInt16(response, 4) == 0) return -1; // no question echoed
        return response[3] & 0x0F;
    }
}

public sealed class DnsDiagnosticsService
{
    private readonly HttpClient _http;
    private readonly Func<string, string, CancellationToken, Task<DnsDiagnosticRow>> _udpProbe;
    private readonly Func<string, string, string, CancellationToken, Task<DnsDiagnosticRow>> _dotProbe;

    public DnsDiagnosticsService(HttpMessageHandler? handler = null, Func<string, string, CancellationToken, Task<DnsDiagnosticRow>>? udpProbe = null,
        Func<string, string, string, CancellationToken, Task<DnsDiagnosticRow>>? dotProbe = null)
    {
        handler ??= new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5), AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(6) };
        _udpProbe = udpProbe ?? ((title, server, token) => ProbeUdpAsync(title, server, token));
        _dotProbe = dotProbe ?? ((title, server, host, token) => ProbeDotAsync(title, server, host, token));
    }

    public static bool IsValidDohAnswer(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("Status", out var st) || st.GetInt32() != 0) return false;
            if (!root.TryGetProperty("Answer", out var answers) || answers.ValueKind != JsonValueKind.Array) return false;
            foreach (var a in answers.EnumerateArray())
            {
                if (a.TryGetProperty("type", out var type) && type.TryGetInt32(out int t) && t == 1 &&
                    a.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String && IPAddress.TryParse(data.GetString(), out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
                    return true;
            }
            return false;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Tests public DoH endpoints and plain UDP reachability of their primary IPv4 resolvers. Nothing is changed.</summary>
    public async Task<DnsDiagnosticReport> RunAsync(DnsStatus status, CancellationToken ct = default)
    {
        var report = new DnsDiagnosticReport();
        var probes = new (string Title, string Endpoint, bool IsDoh, Func<CancellationToken, Task<DnsDiagnosticRow>> Run)[]
        {
            ("Google DNS · DoH", "dns.google", true, c => ProbeDohAsync("Google DNS", "dns.google", "https://dns.google/resolve?name=example.com&type=A", c)),
            ("Cloudflare DNS · DoH", "cloudflare-dns.com", true, c => ProbeDohAsync("Cloudflare DNS", "cloudflare-dns.com", "https://cloudflare-dns.com/dns-query?name=example.com&type=A", c)),
            ("Google DNS · UDP 53", "8.8.8.8", false, c => _udpProbe("Google DNS", "8.8.8.8", c)),
            ("Cloudflare DNS · UDP 53", "1.1.1.1", false, c => _udpProbe("Cloudflare DNS", "1.1.1.1", c)),
            ("Google DNS · DoT 853", "8.8.8.8", false, c => _dotProbe("Google DNS", "8.8.8.8", "dns.google", c)),
            ("Cloudflare DNS · DoT 853", "1.1.1.1", false, c => _dotProbe("Cloudflare DNS", "1.1.1.1", "cloudflare-dns.com", c)),
        };
        var tasks = probes.Select(async p =>
        {
            try { return await p.Run(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { return new DnsDiagnosticRow { Title = p.Title, Endpoint = p.Endpoint, IsDoh = p.IsDoh, IsDot = p.Title.Contains("DoT", StringComparison.Ordinal), Ok = false, Status = "ошибка", Detail = ex.Message }; }
        });
        report.Rows = (await Task.WhenAll(tasks).ConfigureAwait(false)).ToList();

        int dohOk = report.Rows.Count(r => r.IsDoh && r.Ok), udpOk = report.Rows.Count(r => !r.IsDoh && !r.IsDot && r.Ok), dotOk = report.Rows.Count(r => r.IsDot && r.Ok);
        report.Summary = dohOk switch
        {
            2 => "Оба DoH-сервера отвечают: Google и Cloudflare доступны.",
            1 => "Отвечает только один DoH-сервер. Второй профиль сейчас недоступен из этой сети.",
            _ => "Ни один контрольный DoH-сервер не ответил. Возможно, HTTPS-запросы к DNS блокируются или нет сети."
        };
        if (dohOk == 2 && udpOk == 0) report.Summary += " Обычный UDP/53 не отвечает — это нормально, если провайдер или сеть ограничивает незашифрованный DNS.";
        report.Summary += dotOk switch
        {
            2 => " DNS-over-TLS (порт 853): оба сервера отвечают.",
            1 => " DNS-over-TLS (порт 853): отвечает только один сервер.",
            _ => " DNS-over-TLS (порт 853) не отвечает ни у одного сервера — сеть может блокировать этот порт."
        };
        report.SummaryEn = dohOk switch
        {
            2 => "Both DoH servers respond: Google and Cloudflare are reachable.",
            1 => "Only one DoH server responds. The other profile is unavailable from this network.",
            _ => "Neither control DoH server responded. HTTPS DNS requests may be blocked or there is no network."
        };
        if (dohOk == 2 && udpOk == 0) report.SummaryEn += " Plain UDP/53 does not respond — this is normal when the provider or network restricts unencrypted DNS.";
        report.SummaryEn += dotOk switch
        {
            2 => " DNS-over-TLS (port 853): both servers respond.",
            1 => " DNS-over-TLS (port 853): only one server responds.",
            _ => " DNS-over-TLS (port 853): neither server responds — the network may block this port."
        };

        bool hasAdapter = status.Adapters.Count > 0;
        if (!hasAdapter) report.Advice = "Активный сетевой адаптер не найден. Подключитесь к сети и повторите проверку.";
        else if (status.IsManagedOnPc && status.MatchesPreset && dohOk > 0)
            report.Advice = "Защищённый DNS включён на ПК, выбранный профиль совпадает с настройками адаптера, контрольный DoH-запрос прошёл. Настройки выглядят согласованными.";
        else if (status.IsManagedOnPc && status.MatchesPreset)
            report.Advice = "DNS на адаптере задан, но контрольный DoH-запрос не прошёл. Проверьте подключение к сети или выберите другой профиль.";
        else if (status.IsManagedOnPc)
            report.Advice = "На ПК включён другой DNS-профиль. Откройте нужный профиль в списке слева и нажмите «Применить заново», если хотите переключить.";
        else if (status.Adapters.Any(a => a.IsStatic) && !status.DohEnabled)
            report.Advice = "На адаптере заданы статические DNS-серверы, но Windows DoH выключен. Включите защищённый DNS на ПК или верните автоматический режим.";
        else
            report.Advice = "Адаптер получает DNS автоматически от роутера. Какой вышестоящий resolver использует роутер, Windows и приложение не видят; для шифрования DNS включите защищённый профиль на ПК.";
        report.CheckedAtLocal = DateTime.Now;
        return report;
    }

    private async Task<DnsDiagnosticRow> ProbeDohAsync(string title, string endpoint, string url, CancellationToken ct)
    {
        var row = new DnsDiagnosticRow { Title = title, Endpoint = endpoint + " · HTTPS/DoH", IsDoh = true };
        var sw = Stopwatch.StartNew();
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept", "application/dns-json");
        req.Headers.TryAddWithoutValidation("User-Agent", "ZapretControl-DnsCheck");
        try
        {
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) { row.Status = $"HTTP {(int)resp.StatusCode}"; row.Detail = "DoH-сервер не принял контрольный запрос."; return row; }
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            sw.Stop(); row.LatencyMs = (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds);
            bool valid = IsValidDohAnswer(json);
            row.Ok = valid; row.Status = valid ? "отвечает" : "некорректный ответ"; row.Detail = valid ? "example.com → A-запись получена" : "Ответ не содержит A-запись example.com.";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { row.Status = "таймаут"; row.Detail = "Нет ответа в пределах 6 секунд."; }
        catch (HttpRequestException ex) { row.Status = "нет соединения"; row.Detail = ex.Message; }
        return row;
    }

    private static async Task<DnsDiagnosticRow> ProbeUdpAsync(string title, string server, CancellationToken ct)
    {
        var row = new DnsDiagnosticRow { Title = title, Endpoint = server + " · UDP/53" };
        ushort id = (ushort)RandomNumberGenerator.GetInt32(1, 65536);
        byte[] query = DnsWireFormat.BuildQuery("example.com", id);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var sw = Stopwatch.StartNew();
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Parse(server), 53), timeout.Token).ConfigureAwait(false);
            await socket.SendAsync(query, SocketFlags.None, timeout.Token).ConfigureAwait(false);
            byte[] buffer = new byte[2048];
            int n = await socket.ReceiveAsync(buffer, SocketFlags.None, timeout.Token).ConfigureAwait(false);
            sw.Stop(); row.LatencyMs = (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds);
            int rcode = DnsWireFormat.ResponseCode(buffer.AsSpan(0, n), id);
            row.Ok = rcode == 0; row.Status = rcode switch { 0 => "отвечает", 2 => "SERVFAIL", 3 => "NXDOMAIN", 5 => "REFUSED", -1 => "посторонний пакет", _ => $"RCODE {rcode}" };
            row.Detail = rcode == 0 ? "example.com → A-запись получена" : "Сервер не дал успешный ответ на контрольный запрос.";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { row.Status = "таймаут"; row.Detail = "UDP/53 не ответил за 3 секунды. Возможно, порт ограничен сетью."; }
        catch (SocketException ex) { row.Status = "нет соединения"; row.Detail = ex.Message; }
        return row;
    }

    /// <summary>Performs a real DNS-over-TLS A query (RFC 7858): system certificate validation, SNI, 2-byte length framing.
    /// A successful probe requires a cryptographically valid TLS connection and a matching NOERROR DNS response.</summary>
    public static async Task<DnsDiagnosticRow> ProbeDotAsync(string title, string server, string tlsHost, CancellationToken ct)
    {
        var row = new DnsDiagnosticRow { Title = title + " · DoT", Endpoint = server + " · DoT/853 (" + tlsHost + ")", IsDot = true };
        ushort id = (ushort)RandomNumberGenerator.GetInt32(1, 65536);
        byte[] query = DnsWireFormat.BuildQuery("example.com", id);
        var frame = new byte[query.Length + 2]; frame[0] = (byte)(query.Length >> 8); frame[1] = (byte)query.Length; query.CopyTo(frame, 2);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var sw = Stopwatch.StartNew();
        try
        {
            using var tcp = new TcpClient(AddressFamily.InterNetwork);
            await tcp.ConnectAsync(IPAddress.Parse(server), 853, timeout.Token).ConfigureAwait(false);
            using var tls = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = tlsHost, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck }, timeout.Token).ConfigureAwait(false);
            await tls.WriteAsync(frame, timeout.Token).ConfigureAwait(false);
            byte[] lengthBytes = new byte[2];
            await ReadExactAsync(tls, lengthBytes, timeout.Token).ConfigureAwait(false);
            int length = (lengthBytes[0] << 8) | lengthBytes[1];
            if (length < 12 || length > 4096) { row.Status = "некорректный ответ"; row.Detail = "DoT-сервер вернул недопустимую длину DNS-сообщения."; return row; }
            byte[] answer = new byte[length];
            await ReadExactAsync(tls, answer, timeout.Token).ConfigureAwait(false);
            sw.Stop(); row.LatencyMs = (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds);
            int rcode = DnsWireFormat.ResponseCode(answer, id);
            row.Ok = rcode == 0; row.Status = rcode switch { 0 => "отвечает", 2 => "SERVFAIL", 3 => "NXDOMAIN", 5 => "REFUSED", -1 => "посторонний пакет", _ => $"RCODE {rcode}" };
            row.Detail = rcode == 0 ? "Защищённый TLS-канал и A-ответ example.com получены." : "TLS-соединение установлено, но DNS-ответ не подтверждает работу резолвера.";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { row.Status = "таймаут"; row.Detail = "TLS/DNS-обмен по порту 853 не завершился за 5 секунд. Возможно, порт ограничен сетью."; }
        catch (AuthenticationException ex) { row.Status = "TLS не проверен"; row.Detail = ex.Message; }
        catch (SocketException ex) { row.Status = "нет соединения"; row.Detail = ex.Message; }
        catch (IOException ex) { row.Status = "обрыв соединения"; row.Detail = ex.Message; }
        return row;
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read, buffer.Length - read), ct).ConfigureAwait(false);
            if (n == 0) throw new IOException("Соединение закрыто до получения полного DNS-ответа.");
            read += n;
        }
    }
}
