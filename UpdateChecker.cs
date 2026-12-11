using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace SarjTray;

/// <summary>GitHub'daki son sürüm bilgisi.</summary>
public sealed record UpdateInfo(Version Version, string PageUrl, string? DownloadUrl);

/// <summary>
/// GitHub'daki son sürümü denetler, yeni sürümün setup'ını indirip sessiz kurulumla çalıştırır.
/// </summary>
public static class UpdateChecker
{
    const string LatestApi = "https://api.github.com/repos/kavel30n/battery/releases/latest";
    const string ReleasesPage = "https://github.com/kavel30n/battery/releases/latest";
    const string AssetName = "SarjTray-Setup.exe";

    // Sıra önemli: statik alanlar yukarıdan aşağı başlatılır, Http oluşturulurken Current hazır olmalı
    public static Version Current { get; } = Normalize(typeof(UpdateChecker).Assembly.GetName().Version ?? new Version(0, 0, 0));

    static readonly HttpClient Http = CreateClient();

    /// <summary>Test için: SarjTray.exe --fake-update 9.9.9 ile bu sürüm GitHub'dakinin yerine kullanılır.</summary>
    public static Version? FakeVersion { get; set; }

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"SarjTray/{Current}");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>Yeni sürüm varsa bilgisini, yoksa null döner. Ağ hatasında istisna fırlatır.</summary>
    public static async Task<UpdateInfo?> CheckAsync()
    {
        if (FakeVersion is Version fake)
            return fake > Current ? new UpdateInfo(fake, ReleasesPage, null) : null;

        using var resp = await Http.GetAsync(LatestApi);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // henüz sürüm yok
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;

        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return null;

        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest)) return null;
        latest = Normalize(latest);
        if (latest <= Current) return null;

        string page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPage : ReleasesPage;
        string? download = null;
        if (root.TryGetProperty("assets", out var assets))
            download = assets.EnumerateArray()
                .Where(a => string.Equals(a.GetProperty("name").GetString(), AssetName, StringComparison.OrdinalIgnoreCase))
                .Select(a => a.GetProperty("browser_download_url").GetString())
                .FirstOrDefault();
        return new UpdateInfo(latest, page, download);
    }

    /// <summary>Setup'ı %TEMP% altına indirip sessiz kurulumla başlatır. Kurulum uygulamayı kapatıp yeniden açar.</summary>
    public static async Task DownloadAndInstallAsync(UpdateInfo info)
    {
        if (info.DownloadUrl == null) { OpenPage(info); return; }

        var path = Path.Combine(Path.GetTempPath(), $"SarjTray-Setup-{info.Version}.exe");
        var tmp = path + ".part";
        using (var resp = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            resp.EnsureSuccessStatusCode();
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = File.Create(tmp);
            await src.CopyToAsync(dst);
        }
        File.Move(tmp, path, overwrite: true);

        // /SILENT: sihirbaz yok, yalnızca ilerleme penceresi. Önceki kurulum klasörü ve seçenekleri korunur.
        Process.Start(new ProcessStartInfo(path, "/SILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true });
    }

    public static void OpenPage(UpdateInfo info) =>
        Process.Start(new ProcessStartInfo(info.PageUrl) { UseShellExecute = true });
}
