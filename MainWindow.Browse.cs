using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LiveWall;

/// <summary>
/// Pixabay sekmesi: Pixabay'in video sayfası arayüzün üstüne yerleştirilen ikinci bir WebView2'de açılır. Hesap ya da
/// API anahtarı gerekmez. Kullanıcı sitede "Download"a basınca dosya Videolar\LiveWall klasörüne indirilir ve
/// kütüphaneye eklenir. Sayfa sadece pixabay.com'da gezinir; başka bağlantılar varsayılan tarayıcıda açılır.
/// Pixabay lisansı videoların ücretsiz kullanımına izin verir.
/// </summary>
public partial class MainWindow
{
    private const string PixabayHome = "https://pixabay.com/videos/";
    private const string PixabayName = "Pixabay";

    private static readonly HashSet<string> MediaExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".mov", ".webm", ".mkv", ".jpg", ".jpeg", ".png" };
    private static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".mov", ".webm", ".mkv" };

    private const long MaxDownload = 4L * 1024 * 1024 * 1024; // 4 GB

    private static readonly HttpClient Http = CreateHttp();

    /// <summary>
    /// Sayfa yüklenince çerez bandında "Tümünü reddet"e basar (sadece zorunlu çerezler kalır): kullanıcı her açılışta
    /// bu bantla uğraşmasın.
    /// </summary>
    private const string PixabayHelperScript = """
        (() => {
          const tidy = () => {
            document.querySelector('#onetrust-reject-all-handler')?.click();
          };
          // Betik belge oluşurken çalışır; o an documentElement yok, belgenin kendisi gözlenir.
          new MutationObserver(tidy).observe(document, { childList: true, subtree: true });
          addEventListener('DOMContentLoaded', tidy);
        })();
        """;

    private WebView2? _browse;
    private bool _browseStarting, _browseWanted;
    private Rect _browseRect;
    private int _activeDownloads;

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(30),
            DefaultRequestVersion = System.Net.HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) LiveWall/1.1");
        return h;
    }

    private static bool IsPixabay(Uri u)
    {
        if (u.Scheme != Uri.UriSchemeHttps) return false;
        string h = u.Host.ToLowerInvariant();
        return h == "pixabay.com" || h.EndsWith(".pixabay.com");
    }

    private static bool IsVideoUrl(Uri u) =>
        u.Scheme == Uri.UriSchemeHttps && VideoExt.Contains(Path.GetExtension(u.AbsolutePath));

    // ---------- Görünüm yerleşimi ----------

    private void OnBrowseView(JsonElement m)
    {
        _browseWanted = Bool(m, "show") ?? false;
        if (_browseWanted)
        {
            double x = Num(m, "x") ?? 0, y = Num(m, "y") ?? 0, w = Num(m, "w") ?? 0, h = Num(m, "h") ?? 0;
            _browseRect = new Rect(Math.Max(0, x), Math.Max(0, y), Math.Max(0, w), Math.Max(0, h));
            if (_browse == null) { StartBrowseView(); return; }
        }
        ApplyBrowseView();
    }

    private void ApplyBrowseView()
    {
        if (_browse == null) return;
        bool show = _browseWanted && _browseRect.Width > 20 && _browseRect.Height > 20;
        if (show)
        {
            _browse.Margin = new Thickness(_browseRect.X, _browseRect.Y, 0, 0);
            _browse.Width = _browseRect.Width;
            _browse.Height = _browseRect.Height;
        }
        _browse.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        // İki WebView2 de ayrı Win32 alt pencere: sonradan eklenen, arayüzün arkasında kalabiliyor. En üste al.
        if (show && _browse.Handle != IntPtr.Zero)
            SetWindowPos(_browse.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // NOSIZE|NOMOVE|NOACTIVATE
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    private async void StartBrowseView()
    {
        if (_browseStarting) return;
        _browseStarting = true;
        var v = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 18, 20, 30),
        };
        Root.Children.Add(v);
        try
        {
            await v.EnsureCoreWebView2Async(await WebEnv.GetAsync());
        }
        catch (Exception ex)
        {
            Log.Write("Pixabay görünümü açılamadı: " + ex.Message);
            Root.Children.Remove(v);
            _browseStarting = false;
            Toast("Pixabay açılamadı.", "error");
            return;
        }
        _browseStarting = false;
        if (_closed) { v.Dispose(); return; }
        _browse = v;

        var core = v.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("LIVEWALL_DEVTOOLS") == "1";
        await core.AddScriptToExecuteOnDocumentCreatedAsync(PixabayHelperScript);
        core.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) { e.Cancel = true; return; }
            if (IsPixabay(u)) { PostBrowseNav(true); return; }
            e.Cancel = true;
            // Doğrudan video dosyasına giden bağlantı (Pixabay CDN): tarayıcıda oynatmak yerine indir.
            if (IsVideoUrl(u)) { _ = DownloadDirect(u, core.Source, core.DocumentTitle); return; }
            OpenExternal(u);
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) return;
            if (IsPixabay(u)) core.Navigate(u.AbsoluteUri);
            else if (IsVideoUrl(u)) _ = DownloadDirect(u, core.Source, core.DocumentTitle);
            else OpenExternal(u);
        };
        core.DownloadStarting += OnDownloadStarting;
        core.NavigationCompleted += (_, _) => PostBrowseNav(false);
        core.HistoryChanged += (_, _) => PostBrowseNav(false);
        core.Navigate(PixabayHome);
        ApplyBrowseView();
    }

    private static void OpenExternal(Uri u)
    {
        if (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) OpenUrl(u.AbsoluteUri);
    }

    private void PostBrowseNav(bool loading)
    {
        var core = _browse?.CoreWebView2;
        if (core == null) return;
        Post(new JsonObject
        {
            ["type"] = "browseNav",
            ["loading"] = loading,
            ["canBack"] = core.CanGoBack,
            ["canForward"] = core.CanGoForward,
            ["title"] = core.DocumentTitle,
        });
    }

    private void OnBrowseNav(string? action)
    {
        var core = _browse?.CoreWebView2;
        if (core == null) return;
        switch (action)
        {
            case "back": if (core.CanGoBack) core.GoBack(); break;
            case "forward": if (core.CanGoForward) core.GoForward(); break;
            case "reload": core.Reload(); break;
            case "home": core.Navigate(PixabayHome); break;
            case "external":
                if (Uri.TryCreate(core.Source, UriKind.Absolute, out var u) && IsPixabay(u)) OpenUrl(u.AbsoluteUri);
                break;
        }
    }

    private void DisposeBrowseView()
    {
        try { _browse?.Dispose(); } catch { /* önemli değil */ }
        _browse = null;
    }

    // ---------- İndirme ----------

    private static string UniquePath(string fileName)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "LiveWall");
        Directory.CreateDirectory(dir);
        var name = Regex.Replace(Path.GetFileNameWithoutExtension(fileName), @"[^\p{L}\p{N}\-_. ]", "_").Trim(' ', '.');
        if (name.Length == 0) name = "video";
        if (name.Length > 80) name = name[..80];
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var p = Path.Combine(dir, name + ext);
        for (int i = 2; File.Exists(p); i++) p = Path.Combine(dir, $"{name} ({i}){ext}");
        return p;
    }

    /// <summary>Sayfa başlığı ya da dosya adından okunur bir ad (yedek).</summary>
    private static string TitleFor(string? pageUrl, string? pageTitle, string file)
    {
        if (Uri.TryCreate(pageUrl, UriKind.Absolute, out var u) &&
            Regex.IsMatch(u.AbsolutePath, @"/videos?/[^/]*\d[^/]*/?$") && !string.IsNullOrWhiteSpace(pageTitle))
        {
            var t = Regex.Split(pageTitle, @"\s[-|–·]\s")[0].Trim();
            t = Regex.Replace(t, @"\b(free|stock|video|footage|download)\b", "", RegexOptions.IgnoreCase).Trim(' ', '-', '|');
            if (t.Length >= 3) return t;
        }
        var n = Path.GetFileNameWithoutExtension(file).Replace('_', ' ').Replace('-', ' ');
        n = Regex.Replace(n, @"\b(pixabay|\d{3,}|uhd|hd|sd|large|medium|small|tiny|\d+x\d+|\d+p|\d+fps)\b", " ", RegexOptions.IgnoreCase);
        n = Regex.Replace(n, @"\s+", " ").Trim();
        return n.Length >= 3 ? char.ToUpper(n[0]) + n[1..] : "Video";
    }

    /// <summary>
    /// Liste sayfasından indirilen videonun adı: sayfada "/videos/&lt;ad&gt;-&lt;numara&gt;/" biçimindeki bağlantıyı,
    /// indirme adresindeki ya da dosya adındaki numarayla bulur. Bulamazsa TitleFor.
    /// </summary>
    private static async Task<string> ResolveTitle(CoreWebView2? core, string? downloadUri, string file, string? page, string? pageTitle)
    {
        string fallback = TitleFor(page, pageTitle, file);
        try
        {
            var m = Regex.Match((downloadUri ?? "") + " " + file, @"(?<![\d])(\d{5,12})(?![\d])");
            if (core == null || !m.Success) return fallback;
            string id = m.Groups[1].Value;
            string js = "(() => { const re = /\\/videos?\\/([a-z0-9-]+)-" + id + "\\/?$/i;" +
                        " for (const a of document.querySelectorAll('a[href]')) { const x = re.exec(new URL(a.href).pathname); if (x) return x[1]; }" +
                        " return null; })()";
            var slug = JsonSerializer.Deserialize<string?>(await core.ExecuteScriptAsync(js));
            if (string.IsNullOrWhiteSpace(slug)) return fallback;
            var t = string.Join(' ', slug.Split('-', StringSplitOptions.RemoveEmptyEntries));
            return t.Length >= 3 ? char.ToUpper(t[0]) + t[1..] : fallback;
        }
        catch { return fallback; }
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var op = e.DownloadOperation;
        string suggested = Path.GetFileName(e.ResultFilePath);
        if (!MediaExt.Contains(Path.GetExtension(suggested)))
        {
            e.Cancel = true;
            Toast("Sadece video ve resim dosyaları indirilebilir.", "error");
            return;
        }
        var core = _browse?.CoreWebView2;
        string? page = core?.Source, title = core?.DocumentTitle;
        var path = UniquePath(suggested);
        e.ResultFilePath = path;
        e.Handled = true; // tarayıcının indirme kutusu açılmasın; ilerlemeyi biz gösteriyoruz

        _activeDownloads++;
        string name = TitleFor(page, title, suggested);
        var named = ResolveTitle(core, op.Uri, suggested, page, title);
        named.ContinueWith(t => name = t.Result, TaskScheduler.FromCurrentSynchronizationContext());
        PostDownload(name, 0, op.TotalBytesToReceive is ulong t0 ? (long)t0 : 0);
        DateTime last = DateTime.MinValue;
        op.BytesReceivedChanged += (_, _) =>
        {
            if ((DateTime.Now - last).TotalMilliseconds < 250) return;
            last = DateTime.Now;
            PostDownload(name, op.BytesReceived, op.TotalBytesToReceive is ulong t ? (long)t : 0);
        };
        op.StateChanged += (_, _) =>
        {
            if (op.State == CoreWebView2DownloadState.InProgress) return;
            _activeDownloads--;
            if (op.State == CoreWebView2DownloadState.Completed)
                named.ContinueWith(t => Downloaded(path, t.Result, page), TaskScheduler.FromCurrentSynchronizationContext());
            else
            {
                Log.Write($"İndirme yarıda kaldı ({op.InterruptReason}): {op.Uri}");
                Toast("İndirme tamamlanamadı.", "error");
                PostDownload(null, 0, 0);
            }
        };
    }

    /// <summary>Video dosyasına doğrudan bağlantı (Pixabay CDN): kendimiz indiririz.</summary>
    private async Task DownloadDirect(Uri u, string? page, string? title)
    {
        string file = Path.GetFileName(u.AbsolutePath);
        string path = UniquePath(file);
        string name = await ResolveTitle(_browse?.CoreWebView2, u.AbsoluteUri, file, page, title);
        string tmp = path + ".part";
        _activeDownloads++;
        try
        {
            using var resp = await Http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? 0;
            if (total > MaxDownload) throw new IOException("dosya çok büyük");
            PostDownload(name, 0, total);
            await using (var input = await resp.Content.ReadAsStreamAsync())
            await using (var output = File.Create(tmp))
            {
                var buf = new byte[1 << 16];
                long got = 0; var last = DateTime.MinValue; int n;
                while ((n = await input.ReadAsync(buf)) > 0)
                {
                    await output.WriteAsync(buf.AsMemory(0, n));
                    got += n;
                    if (got > MaxDownload) throw new IOException("dosya çok büyük");
                    if ((DateTime.Now - last).TotalMilliseconds >= 250) { last = DateTime.Now; PostDownload(name, got, total); }
                }
            }
            File.Move(tmp, path);
            _activeDownloads--;
            Downloaded(path, name, page);
        }
        catch (Exception ex)
        {
            _activeDownloads--;
            try { File.Delete(tmp); } catch { }
            Log.Write($"İndirme başarısız ({u}): {ex.Message}");
            Toast("İndirme başarısız oldu.", "error");
            PostDownload(null, 0, 0);
        }
    }

    private void Downloaded(string path, string title, string? page)
    {
        var item = Library.Add(path);
        if (item == null) { Toast("İndirilen dosya eklenemedi.", "error"); PostDownload(null, 0, 0); return; }
        item.Title = title;
        item.Credit = PixabayName + " · ücretsiz lisans";
        item.SourceUrl = Uri.TryCreate(page, UriKind.Absolute, out var pu) && IsPixabay(pu) ? pu.AbsoluteUri : PixabayHome;
        Library.Save();
        Log.Write($"Pixabay indirildi: {path}");
        PushState();
        Post(new JsonObject { ["type"] = "added", ["id"] = item.Id, ["quiet"] = true });
        Toast($"\"{title}\" kütüphaneye eklendi", "ok");
        PostDownload(null, 0, 0);
    }

    private void PostDownload(string? name, long got, long total) =>
        Post(new JsonObject
        {
            ["type"] = "download",
            ["name"] = name,
            ["got"] = got,
            ["total"] = total,
            ["active"] = _activeDownloads,
        });
}
