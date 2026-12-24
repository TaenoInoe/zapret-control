using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class AppUpdateInfo
{
    public bool Ok { get; set; }
    public bool HasUpdate { get; set; }
    /// <summary>True for a verified older stable release selected explicitly for rollback.</summary>
    public bool IsRollback { get; set; }
    public string CurrentVersion { get; set; } = "";
    public string LatestVersion { get; set; } = "";
    public string ReleaseName { get; set; } = "";
    public string Notes { get; set; } = "";
    public string PublishedAt { get; set; } = "";
    public string HtmlUrl { get; set; } = "";
    public bool Prerelease { get; set; }
    public string AssetApiUrl { get; set; } = "";
    public string AssetName { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long InstallerSize { get; set; }
    public string Message { get; set; } = "";
    public DateTime CheckedAtLocal { get; set; } = DateTime.Now;
}

/// <summary>Signed updater for public GitHub Releases. Public requests are anonymous; an optional user-supplied
/// token is used only for private channels/forks or a higher API rate limit. Every manifest is verified with the pinned RSA key.</summary>
public sealed class SelfUpdateService
{
    public const string DefaultApiBase = "https://api.github.com";
    public const string ManifestAssetName = "zapret-update.json";
    private static readonly Regex RepoRx = new(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.Compiled);
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private readonly HttpClient _http;
    private readonly string? _publicKeyPem;
    private readonly string _apiBase;

    public SelfUpdateService(AppPaths paths, LogService log, HttpMessageHandler? handler = null, string? publicKeyPem = null, string? apiBase = null)
    {
        _paths = paths; _log = log; _publicKeyPem = publicKeyPem; _apiBase = (apiBase ?? DefaultApiBase).TrimEnd('/');
        handler ??= new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(12), AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static bool IsValidRepo(string? repo) => !string.IsNullOrWhiteSpace(repo) && RepoRx.IsMatch(repo.Trim());

    public string UpdatesDir => Path.Combine(_paths.ControlDir, "updates");

    public async Task<AppUpdateInfo> CheckAsync(string repo, string token, bool includePrerelease, string currentVersion, CancellationToken ct = default, bool rollback = false)
    {
        var result = new AppUpdateInfo { CurrentVersion = currentVersion, CheckedAtLocal = DateTime.Now };
        repo = (repo ?? "").Trim().Trim('/');
        token = NormalizeToken(token);
        if (!IsValidRepo(repo)) { result.Message = "Укажите репозиторий в формате владелец/репозиторий, например TaenoInoe/zapret-control-panel."; return result; }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            string api = $"{_apiBase}/repos/{repo}/releases?per_page=30";
            using var req = NewRequest(HttpMethod.Get, api, token, "application/vnd.github+json");
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                result.Message = resp.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "GitHub не принял сохранённый токен (HTTP 401). Проверьте срок действия и правильность токена или очистите его — публичные релизы доступны без токена.",
                    HttpStatusCode.Forbidden => token.Length > 0
                        ? "GitHub запретил доступ (HTTP 403). Токену нужно право Contents: Read для этого репозитория или исчерпан лимит запросов."
                        : "GitHub ограничил частоту анонимных запросов (HTTP 403). Повторите позже.",
                    HttpStatusCode.NotFound => token.Length > 0
                        ? "Репозиторий не найден или токен не имеет к нему доступа (HTTP 404)."
                        : "Публичный репозиторий не найден (HTTP 404). Проверьте адрес; для приватного канала может понадобиться свой read-only токен.",
                    _ => $"GitHub ответил HTTP {(int)resp.StatusCode}. Повторите позже.",
                };
                return result;
            }
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) { result.Message = "GitHub вернул неожиданный ответ вместо списка релизов."; return result; }
            ReleaseCandidate? best = null;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (Bool(item, "draft")) continue;
                bool pre = Bool(item, "prerelease");
                if (pre && (!includePrerelease || rollback)) continue;
                string tag = Str(item, "tag_name");
                if (!SemVer.TryParse(tag, out var parsed)) continue;
                if (rollback && (!SemVer.TryParse(currentVersion, out var currentParsed) || parsed.CompareTo(currentParsed) >= 0 || !SemVer.TryCompare(tag, "3.19.0", out int supported) || supported < 0)) continue;
                if (best is null || parsed.CompareTo(best.Parsed) > 0)
                    best = new ReleaseCandidate { Parsed = parsed, Tag = tag, Name = Str(item, "name"), Body = Str(item, "body"), Url = Str(item, "html_url"), PublishedAt = Str(item, "published_at"), Prerelease = pre, Assets = ParseAssets(item) };
            }
        if (best is null) { result.Message = rollback ? $"Не найден подписанный стабильный релиз старше {currentVersion} с совместимой схемой настроек (3.19.0 или новее)." : includePrerelease ? "В репозитории пока нет опубликованных релизов." : "В репозитории пока нет стабильных релизов. Можно включить предварительные версии."; return result; }
            var manifestAsset = best.Assets.FirstOrDefault(a => a.Name.Equals(ManifestAssetName, StringComparison.OrdinalIgnoreCase));
            if (manifestAsset is null || manifestAsset.Url.Length == 0) { result.Message = $"В релизе {best.Tag} нет подписанного манифеста {ManifestAssetName}."; return result; }
            if (manifestAsset.Size > 1024 * 1024) { result.Message = "Манифест обновления неожиданно большой — отклонён."; return result; }
            using var manifestReq = NewRequest(HttpMethod.Get, manifestAsset.Url, token, "application/octet-stream");
            using var manifestResp = await _http.SendAsync(manifestReq, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!manifestResp.IsSuccessStatusCode) { result.Message = $"Не удалось скачать манифест релиза (HTTP {(int)manifestResp.StatusCode})."; return result; }
            string envelope = await manifestResp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (envelope.Length > 1024 * 1024) { result.Message = "Манифест обновления неожиданно большой — отклонён."; return result; }
            UpdateManifest manifest;
            try { manifest = UpdateSecurity.VerifyEnvelope(envelope, _publicKeyPem); }
            catch (Exception ex) when (ex is CryptographicException or InvalidDataException or JsonException)
            {
                result.Message = "Проверка подписи не пройдена: " + ex.Message;
                _log.Warn("ОБНОВЛЕНИЯ", $"Релиз {best.Tag} отклонён: {ex.Message}");
                return result;
            }
            if (!SemVer.TryParse(manifest.Version, out var manifestVer) || manifestVer.CompareTo(best.Parsed) != 0)
            { result.Message = $"Версия в подписанном манифесте ({manifest.Version}) не совпадает с тегом релиза {best.Tag}."; return result; }
            var installer = best.Assets.FirstOrDefault(a => a.Name.Equals(manifest.Installer.AssetName, StringComparison.OrdinalIgnoreCase));
            if (installer is null) { result.Message = $"В релизе нет установщика {manifest.Installer.AssetName}, указанного в манифесте."; return result; }
            if (installer.Size != manifest.Installer.Size) { result.Message = "Размер установщика в релизе не совпадает с подписанным манифестом."; return result; }
            if (!SemVer.TryCompare(manifest.Version, currentVersion, out int cmp)) { result.Message = "Не удалось сравнить версии обновления."; return result; }
            result.Ok = true;
        result.IsRollback = rollback;
        result.HasUpdate = !rollback && cmp > 0;
            result.LatestVersion = manifest.Version;
            result.ReleaseName = best.Name.Length > 0 ? best.Name : $"Zapret Control Panel {manifest.Version}";
            result.Notes = manifest.Notes;
            result.PublishedAt = manifest.PublishedAt.Length > 0 ? manifest.PublishedAt : best.PublishedAt;
            result.HtmlUrl = best.Url;
            result.Prerelease = best.Prerelease;
            result.AssetApiUrl = installer.Url;
            result.AssetName = manifest.Installer.AssetName;
            result.Sha256 = manifest.Installer.Sha256.ToLowerInvariant();
            result.InstallerSize = manifest.Installer.Size;
        result.Message = rollback
            ? $"Доступен откат на подписанную версию {manifest.Version}. Текущая установленная версия {currentVersion} будет заменена; настройки схемы 3.19+ совместимы."
            : result.HasUpdate
                ? $"Доступно обновление {manifest.Version}" + (best.Prerelease ? " (предварительная версия)" : "") + $". Установлена {currentVersion}."
                : $"Установлена актуальная версия {currentVersion}.";
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { result.Message = "GitHub не ответил вовремя. Проверьте подключение и повторите."; return result; }
        catch (Exception ex)
        {
            result.Message = "Не удалось проверить обновления: " + ex.Message;
            _log.Warn("ОБНОВЛЕНИЯ", result.Message);
            return result;
        }
    }

    public async Task<string> DownloadInstallerAsync(AppUpdateInfo info, string token, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!info.Ok || (!info.HasUpdate && !info.IsRollback) || info.AssetApiUrl.Length == 0) throw new InvalidOperationException("Нет подтверждённого обновления или отката для загрузки.");
        token = NormalizeToken(token);
        string dir = Path.Combine(UpdatesDir, info.LatestVersion);
        Directory.CreateDirectory(dir);
        string dest = Path.Combine(dir, info.AssetName);
        if (File.Exists(dest) && new FileInfo(dest).Length == info.InstallerSize && string.Equals(HashFile(dest), info.Sha256, StringComparison.OrdinalIgnoreCase))
        { progress?.Report(1); return dest; }
        string tmp = dest + ".download";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            using var req = NewRequest(HttpMethod.Get, info.AssetApiUrl, token, "application/octet-stream");
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"Не удалось скачать установщик: GitHub ответил HTTP {(int)resp.StatusCode}.");
            long total = resp.Content.Headers.ContentLength is long len && len > 0 ? len : info.InstallerSize;
            if (total != info.InstallerSize) throw new InvalidDataException("Размер загружаемого файла не совпадает с подписанным манифестом.");
            await using var input = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[131072];
            long written = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                hash.AppendData(buffer, 0, read);
                written += read;
                if (written > info.InstallerSize) throw new InvalidDataException("Загруженный файл больше заявленного в манифесте.");
                progress?.Report(Math.Clamp((double)written / info.InstallerSize, 0, 1));
            }
            await output.FlushAsync(timeout.Token).ConfigureAwait(false);
            output.Close();
            string actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (written != info.InstallerSize) throw new InvalidDataException($"Размер загруженного файла ({written}) не совпадает с манифестом ({info.InstallerSize}).");
            if (!string.Equals(actual, info.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("SHA-256 скачанного установщика не совпадает с подписанным манифестом. Файл удалён.");
            File.Move(tmp, dest, true);
            _log.Success("ОБНОВЛЕНИЯ", $"Установщик {info.LatestVersion} скачан и проверен: SHA-256 {actual}.");
            progress?.Report(1);
            return dest;
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>Starts a detached hidden PowerShell helper. It waits for this process to exit, runs the verified installer silently and reopens the app.</summary>
    public OperationResult LaunchInstallerAndRestart(string installerPath)
    {
        try
        {
            if (!File.Exists(installerPath)) return OperationResult.Fail("Установщик не найден: " + installerPath);
            string oldExe = _paths.ExePath;
            string installedDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ZapretControl");
            string afterExe = Path.GetFullPath(oldExe).StartsWith(Path.GetFullPath(installedDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? oldExe : Path.Combine(installedDir, "ZapretControl.exe");
            static string Q(string s) => "'" + s.Replace("'", "''") + "'";
            string ps = "$ErrorActionPreference='SilentlyContinue'; " +
                        $"Wait-Process -Id {Environment.ProcessId} -Timeout 25; Start-Sleep -Milliseconds 700; " +
                        $"$p=Start-Process -FilePath {Q(installerPath)} -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-','/CLOSEAPPLICATIONS' -PassThru -Wait; " +
                        "Start-Sleep -Milliseconds 900; " +
                        $"if(Test-Path -LiteralPath {Q(afterExe)}){{ Start-Process -FilePath {Q(afterExe)} }}";
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(ps));
            var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand " + encoded)
            { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Path.GetDirectoryName(installerPath)! };
            Process.Start(psi);
            _log.Info("ОБНОВЛЕНИЯ", $"Запущен установщик {Path.GetFileName(installerPath)}; приложение перезапустится после установки.");
            return OperationResult.Good("Установка запущена. Приложение закроется и откроется уже в новой версии.");
        }
        catch (Exception ex)
        {
            _log.Error("ОБНОВЛЕНИЯ", "Не удалось запустить установщик: " + ex.Message);
            return OperationResult.Fail("Не удалось запустить установщик: " + ex.Message);
        }
    }

    private HttpRequestMessage NewRequest(HttpMethod method, string url, string token, string accept)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("User-Agent", "ZapretControl-Updater");
        req.Headers.TryAddWithoutValidation("Accept", accept);
        // Public GitHub releases are read anonymously. Never send an empty/invalid Authorization header.
        if (!string.IsNullOrWhiteSpace(token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (url.StartsWith(_apiBase, StringComparison.OrdinalIgnoreCase))
            req.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        return req;
    }

    private static string NormalizeToken(string? token)
    {
        token = (token ?? "").Trim();
        if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) token = token[7..].Trim();
        return token;
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static List<ReleaseAsset> ParseAssets(JsonElement release)
    {
        var list = new List<ReleaseAsset>();
        if (!release.TryGetProperty("assets", out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var a in arr.EnumerateArray())
            list.Add(new ReleaseAsset { Name = Str(a, "name"), Url = Str(a, "url"), Size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0 });
        return list;
    }

    private static string HashFile(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private sealed class ReleaseCandidate
    {
        public SemVer Parsed { get; set; }
        public string Tag { get; set; } = "";
        public string Name { get; set; } = "";
        public string Body { get; set; } = "";
        public string Url { get; set; } = "";
        public string PublishedAt { get; set; } = "";
        public bool Prerelease { get; set; }
        public List<ReleaseAsset> Assets { get; set; } = new();
    }

    private sealed class ReleaseAsset
    {
        public string Name { get; set; } = "";
        public string Url { get; set; } = "";
        public long Size { get; set; }
    }
}
