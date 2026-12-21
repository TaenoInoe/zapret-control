using System.Net.Http;
using System.Text.Json;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class UpdateService
{
    public const string LatestReleaseApi = "https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/latest";
    public const string ReleasesPage = "https://github.com/Flowseal/zapret-discord-youtube/releases/latest";

    public async Task<UpdateInfo> CheckLatestEngineAsync(string installedVersion, CancellationToken ct = default)
    {
        var info = new UpdateInfo { InstalledTag = installedVersion };
        try
        {
            using var handler = new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10) };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
            req.Headers.TryAddWithoutValidation("User-Agent", "ZapretControl/3.0");
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                info.Message = $"GitHub ответил HTTP {(int)resp.StatusCode}. Повторите позже.";
                return info;
            }
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            info.LatestTag = root.TryGetProperty("tag_name", out var tag) ? tag.GetString() ?? "" : "";
            info.Url = root.TryGetProperty("html_url", out var url) ? url.GetString() ?? ReleasesPage : ReleasesPage;
            info.PublishedAt = root.TryGetProperty("published_at", out var pub) ? pub.GetString() ?? "" : "";
            info.Ok = info.LatestTag.Length > 0;
            info.IsNewer = info.Ok && Compare(info.LatestTag, installedVersion) > 0;
            info.Message = !info.Ok ? "Не удалось определить версию последнего релиза."
                : info.IsNewer ? $"Доступна новая версия ядра {info.LatestTag}. Установлена {installedVersion}."
                : $"Установлена актуальная версия ядра {installedVersion}.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            info.Message = "Не удалось проверить обновления: " + ex.Message;
        }
        return info;
    }

    private static int Compare(string a, string b)
    {
        static Version Parse(string s)
        {
            s = s.Trim().TrimStart('v', 'V');
            int dash = s.IndexOf('-'); if (dash >= 0) s = s[..dash];
            return Version.TryParse(s, out var v) ? v : new Version(0, 0);
        }
        return Parse(a).CompareTo(Parse(b));
    }
}
