using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace LiveWall;

/// <summary>
/// Güncelleme denetimi: GitHub'daki en son sürüme bakar (herkese açık API, anahtar gerekmez). Yeni sürüm varsa arayüzün
/// alt çubuğunda "Güncelle" düğmesi çıkar. Kurulum dosyasıyla kurulmuş uygulamada düğme kurulum dosyasını indirir,
/// GitHub'ın verdiği SHA-256 özetiyle doğrular, uygulamayı kapatıp sessiz kurar ve yeni sürümü açar.
/// Geliştirme klasöründen çalışırken düğme sürüm sayfasını açar.
/// </summary>
public partial class MainWindow
{
    private const string ReleasesApi = "https://api.github.com/repos/YigitSezenn/LiveWall/releases/latest";
    private const string ReleasePagePrefix = "https://github.com/YigitSezenn/LiveWall/releases/";
    private const string DownloadPrefix = "https://github.com/YigitSezenn/LiveWall/releases/download/";

    private sealed record UpdateInfo(Version Version, string Page, string? SetupUrl, string? Sha256);

    private UpdateInfo? _update;
    private int _updatePct = -1;          // -1: indirme yok
    private DispatcherTimer? _updateTimer;

    private static readonly HttpClient UpdateHttp = CreateUpdateHttp();

    private static HttpClient CreateUpdateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("LiveWall-Updater");
        return h;
    }

    /// <summary>Çalışan sürüm (csproj'daki Version). Test için LIVEWALL_FAKE_VERSION ile eski gösterilebilir.</summary>
    internal static Version CurrentVersion
    {
        get
        {
            var fake = Environment.GetEnvironmentVariable("LIVEWALL_FAKE_VERSION");
            if (fake != null && Version.TryParse(fake, out var f)) return f;
            var info = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var s = info?.Split('+')[0];
            return s != null && Version.TryParse(s, out var v) ? v : new Version(0, 0, 0);
        }
    }

    private static string VersionText(Version v) => v.Build >= 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";

    /// <summary>Kurulum dosyasıyla mı kuruldu? (Inno Setup kaldırıcısı exe'nin yanında durur.)</summary>
    private static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    /// <summary>Açılıştan kısa süre sonra ve sonra 12 saatte bir denetle.</summary>
    private void StartUpdateChecks()
    {
        if (_updateTimer != null) return;
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(12);
            await CheckForUpdateAsync();
        };
        _updateTimer.Start();
    }

    private async Task CheckForUpdateAsync()
    {
        if (_updatePct >= 0) return;
        try
        {
            using var doc = JsonDocument.Parse(await UpdateHttp.GetStringAsync(ReleasesApi));
            var r = doc.RootElement;
            if (r.TryGetProperty("draft", out var d) && d.GetBoolean()) return;
            if (r.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return;
            var tag = r.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest) || latest <= CurrentVersion)
            {
                SetUpdate(null);
                return;
            }

            var page = r.GetProperty("html_url").GetString() ?? "";
            if (!page.StartsWith(ReleasePagePrefix, StringComparison.Ordinal)) page = ReleasePagePrefix + "latest";

            string? setup = null, sha = null;
            foreach (var a in r.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                var url = a.GetProperty("browser_download_url").GetString() ?? "";
                if (!name.StartsWith("LiveWall-Setup", StringComparison.OrdinalIgnoreCase) ||
                    !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    !url.StartsWith(DownloadPrefix, StringComparison.Ordinal)) continue;
                setup = url;
                if (a.TryGetProperty("digest", out var dg) && dg.GetString() is { } dgs &&
                    dgs.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    sha = dgs[7..].ToLowerInvariant();
                break;
            }

            Log.Write($"Güncelleme var: {VersionText(latest)} (çalışan {VersionText(CurrentVersion)})");
            SetUpdate(new UpdateInfo(latest, page, setup, sha));
        }
        catch (Exception ex)
        {
            Log.Write("Güncelleme denetlenemedi: " + ex.Message);
        }
    }

    private void SetUpdate(UpdateInfo? u)
    {
        _update = u;
        PostUpdate();
    }

    private JsonNode? BuildUpdateState() => _update == null ? null : new JsonObject
    {
        ["version"] = VersionText(_update.Version),
        ["installable"] = IsInstalled && _update.SetupUrl != null && _update.Sha256 != null,
        ["pct"] = _updatePct
    };

    private void PostUpdate()
    {
        if (_closed) return;
        Post(new JsonObject { ["type"] = "appUpdate", ["data"] = BuildUpdateState() });
    }

    /// <summary>"Güncelle" düğmesi.</summary>
    private async void OnAppUpdate()
    {
        var u = _update;
        if (u == null || _updatePct >= 0) return;

        // Geliştirme kopyası ya da doğrulanamayan dosya: sürüm sayfasını aç, kullanıcı kendisi kursun.
        if (!IsInstalled || u.SetupUrl == null || u.Sha256 == null)
        {
            OpenUrl(u.Page);
            return;
        }

        var dir = Path.Combine(Path.GetTempPath(), "LiveWall-Update");
        var file = Path.Combine(dir, $"LiveWall-Setup-{VersionText(u.Version)}.exe");
        try
        {
            Directory.CreateDirectory(dir);
            _updatePct = 0;
            PostUpdate();

            using (var res = await UpdateHttp.GetAsync(u.SetupUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                res.EnsureSuccessStatusCode();
                long total = res.Content.Headers.ContentLength ?? 0, got = 0;
                await using var src = await res.Content.ReadAsStreamAsync();
                await using var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
                var buf = new byte[1 << 16];
                int n, last = 0;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n));
                    got += n;
                    int pct = total > 0 ? (int)(got * 100 / total) : 0;
                    if (pct != last) { last = pct; _updatePct = Math.Min(pct, 99); PostUpdate(); }
                }
            }

            string hash;
            await using (var fs = File.OpenRead(file))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
            if (hash != u.Sha256)
            {
                File.Delete(file);
                throw new InvalidDataException("indirilen dosya doğrulanamadı (SHA-256 tutmuyor)");
            }

            Log.Write($"Güncelleme indirildi ve doğrulandı: {file}");
            _updatePct = 100;
            PostUpdate();
            _app.InstallUpdateAndExit(file, AppContext.BaseDirectory);
        }
        catch (Exception ex)
        {
            Log.Write("Güncelleme başarısız: " + ex.Message);
            _updatePct = -1;
            PostUpdate();
            Toast("Güncelleme indirilemedi: " + ex.Message, "error");
        }
    }
}
