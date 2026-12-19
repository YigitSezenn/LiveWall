using System;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LiveWall;

internal enum PlayState { Playing, Paused, Stopped }

/// <summary>
/// Tek bir monitörü kaplayan duvar kağıdı penceresi (video, resim veya web).
/// Durdurulunca (Stopped) içerik tamamen bellekten bırakılır.
/// </summary>
internal sealed class WallpaperWindow : Window
{
    private readonly Grid _root = new();
    private WebView2? _web;

    private IntPtr _hwnd;
    private DesktopHost? _host;
    private int _token;
    private bool _masterMuted = true;
    private double _masterVolume = 0.5;

    // Fare etkileşimi: masaüstü penceresi tıklama/hareket almadığı için imleç yoklanır.
    private readonly DispatcherTimer _mouseTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(33) };
    private Native.POINT _lastCursor;
    private bool _lastInside;
    private bool _lastDown;
    private bool _webReady;
    private int _suspendGen;  // duraklat/devam sırası: yarıda kalan askıya alma eskimiş sayılır

    /// <summary>
    /// Her sayfaya enjekte edilir: uygulamadan gelen fare bilgisini gerçek fare olayına çevirir,
    /// böylece sıradan etkileşimli HTML duvar kağıtları da fareyi takip eder.
    /// </summary>
    private const string MouseBridgeScript = @"(() => {
  if (!window.chrome || !chrome.webview) return;
  let down = false;
  chrome.webview.addEventListener('message', e => {
    const m = e.data;
    if (!m || m.type !== 'mouse') return;
    const x = m.nx * innerWidth, y = m.ny * innerHeight;
    const target = document.elementFromPoint(x, y) || document.body || document.documentElement;
    const opts = { clientX: x, clientY: y, screenX: x, screenY: y, bubbles: true, cancelable: true, view: window, buttons: m.down ? 1 : 0 };
    if (!m.inside) { target.dispatchEvent(new MouseEvent('mouseleave', opts)); window.dispatchEvent(new CustomEvent('livewall-mouse', { detail: m })); return; }
    target.dispatchEvent(new PointerEvent('pointermove', opts));
    target.dispatchEvent(new MouseEvent('mousemove', opts));
    if (m.down && !down) { target.dispatchEvent(new PointerEvent('pointerdown', opts)); target.dispatchEvent(new MouseEvent('mousedown', opts)); }
    if (!m.down && down) { target.dispatchEvent(new PointerEvent('pointerup', opts)); target.dispatchEvent(new MouseEvent('mouseup', opts)); target.dispatchEvent(new MouseEvent('click', opts)); }
    down = m.down;
    window.dispatchEvent(new CustomEvent('livewall-mouse', { detail: m }));
  });
})();";

    public System.Drawing.Rectangle ScreenBounds { get; }
    public string DeviceName { get; }
    public LibraryItem? Item { get; private set; }
    public PlayState State { get; private set; } = PlayState.Playing;

    public event Action<string>? Failed;

    public WallpaperWindow(System.Windows.Forms.Screen screen)
    {
        ScreenBounds = screen.Bounds;
        DeviceName = screen.DeviceName;

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = Brushes.Black;

        _mouseTimer.Tick += (_, _) => PollMouse();
        Content = _root;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            DesktopAttacher.Attach(_hwnd, ScreenBounds, out _host);
        };

        // WPF ilk çizimden sonra boyutu kendi değerine çekebilir; yeniden oturt.
        ContentRendered += (_, _) =>
        {
            if (_host != null) DesktopAttacher.Place(_hwnd, _host, ScreenBounds);
        };
    }

    protected override void OnClosed(EventArgs e)
    {
        _mouseTimer.Stop();
        _token++;
        DisposeWeb();
        base.OnClosed(e);
    }

    /// <summary>Masaüstü katmanı hâlâ geçerli mi? (Explorer yeniden başladıysa false.)</summary>
    public bool CheckHealth()
    {
        if (_host == null) return false;
        if (!DesktopAttacher.IsHealthy(_hwnd, _host)) return false;
        DesktopAttacher.ReassertZOrder(_hwnd, _host);
        return true;
    }

    // ---------- İçerik ----------

    public void SetItem(LibraryItem? item, bool masterMuted, double masterVolume)
    {
        _masterMuted = masterMuted;
        _masterVolume = masterVolume;

        if (item == null && Item == null) return;

        // Aynı duvar kağıdı: baştan yükleme, sadece özellikleri güncelle.
        if (item != null && Item != null && item.Id == Item.Id)
        {
            Item = item;
            ApplyProps();
            return;
        }

        Item = item;
        Unload();
        if (State != PlayState.Stopped) Load();
    }

    public void SetState(PlayState state)
    {
        if (state == State) return;
        var old = State;
        State = state;
        if (Item == null) return;

        if (state == PlayState.Stopped)
        {
            Unload();
            return;
        }

        if (old == PlayState.Stopped)
        {
            Load();
            return;
        }

        if (IsMediaKind(Item.Kind))
            PostPlayer(Item);           // video durur ama son kare ekranda kalır
        else if (state == PlayState.Paused) SuspendWeb();
        else ResumeWeb();
        UpdateMouseTimer();
    }

    // Win11 24H2'de duvar kağıdı penceresi Progman altına katmanlı (WS_EX_LAYERED) alt pencere
    // olarak konur. Bu yapıda WPF'in kendi çizdiği hiçbir şey (MediaElement, Image, arka plan)
    // ekrana çıkmaz; yalnızca alt pencereler (WebView2) görünür. Bu yüzden video ve resim de
    // WebView2 içindeki oynatıcı sayfasıyla gösterilir (Chromium donanım çözümlemesi de daha verimli).
    private static bool IsWebKind(WallpaperKind k) => k == WallpaperKind.Web || k == WallpaperKind.Scene;
    private static bool IsMediaKind(WallpaperKind k) => k == WallpaperKind.Video || k == WallpaperKind.Image;

    private void Load()
    {
        var item = Item;
        if (item == null) return;
        _token++;

        try
        {
            switch (item.Kind)
            {
                case WallpaperKind.Video:
                case WallpaperKind.Image:
                    if (!File.Exists(item.Path)) { Failed?.Invoke("Dosya bulunamadı: " + item.Path); return; }
                    LoadWeb(item);
                    break;

                case WallpaperKind.Web:
                case WallpaperKind.Scene:
                    LoadWeb(item);
                    break;
            }
        }
        catch (Exception ex)
        {
            Failed?.Invoke(ex.Message);
        }
    }

    private void Unload()
    {
        _token++;
        DisposeWeb();
        UpdateMouseTimer();
    }

    private void ApplyProps()
    {
        var it = Item;
        if (it == null) return;

        if (_web?.CoreWebView2 != null)
        {
            _web.CoreWebView2.IsMuted = _masterMuted;
            if (_webReady)
            {
                if (it.Kind == WallpaperKind.Scene) PostProps(it);
                else if (IsMediaKind(it.Kind)) PostPlayer(it);
            }
        }
        UpdateMouseTimer();
    }

    private static App AppRef => (App)Application.Current;

    /// <summary>Sahne özellikleri + genel ayarlar (FPS sınırı, fare) tek mesajda.</summary>
    private static string BuildPropsJson(LibraryItem it)
    {
        var cfg = AppRef.Config;
        var props = new System.Collections.Generic.Dictionary<string, object?>();
        foreach (var kv in it.Props) props[kv.Key] = kv.Value;
        props["_fps"] = cfg.FpsLimit;
        props["_mouse"] = cfg.MouseInteraction;
        return JsonSerializer.Serialize(new { type = "props", props });
    }

    /// <summary>Oynatıcı sayfasının ayarları: dosya, yerleşim, ses, hız, duraklatma.</summary>
    private string BuildPlayerJson(LibraryItem it) => JsonSerializer.Serialize(new
    {
        type = "player",
        src = "https://" + WebEnv.FileHost + "/" + Uri.EscapeDataString(Path.GetFileName(it.Path)),
        kind = it.Kind == WallpaperKind.Video ? "video" : "image",
        fit = it.Stretch switch { StretchMode.Fit => "contain", StretchMode.Stretch => "fill", _ => "cover" },
        volume = Math.Clamp(it.Volume / 100.0 * _masterVolume, 0.0, 1.0),
        speed = Math.Clamp(it.Speed, 0.1, 4.0),
        paused = State != PlayState.Playing
    });

    private void PostPlayer(LibraryItem it)
    {
        try { if (_webReady) _web?.CoreWebView2?.PostWebMessageAsJson(BuildPlayerJson(it)); }
        catch { /* sayfa henüz hazır değil */ }
    }

    private void PostProps(LibraryItem it)
    {
        try { _web?.CoreWebView2?.PostWebMessageAsJson(BuildPropsJson(it)); }
        catch { /* sayfa henüz hazır değil */ }
    }

    // ---------- Fare etkileşimi ----------

    private void UpdateMouseTimer()
    {
        bool want = Item != null && IsWebKind(Item.Kind) && State == PlayState.Playing &&
                    _webReady && AppRef.Config.MouseInteraction;
        if (want && !_mouseTimer.IsEnabled) _mouseTimer.Start();
        else if (!want && _mouseTimer.IsEnabled)
        {
            _mouseTimer.Stop();
            if (_lastInside) SendMouse(_lastCursor, false, false);
            _lastInside = false;
        }
    }

    private void PollMouse()
    {
        if (!Native.GetCursorPos(out var pt)) return;
        var b = ScreenBounds;
        bool onScreen = pt.X >= b.Left && pt.X < b.Right && pt.Y >= b.Top && pt.Y < b.Bottom;

        // Sadece imleç gerçekten masaüstünün üzerindeyse (bir pencerenin değil) etkileşim.
        bool inside = false;
        if (onScreen)
        {
            IntPtr root = Native.GetAncestor(Native.WindowFromPoint(pt), Native.GA_ROOT);
            string cls = root == IntPtr.Zero ? "" : Native.GetClass(root);
            inside = cls == "Progman" || cls == "WorkerW" || root == _hwnd;
        }
        bool down = inside && (Native.GetAsyncKeyState(Native.VK_LBUTTON) & 0x8000) != 0;

        if (pt.X == _lastCursor.X && pt.Y == _lastCursor.Y && inside == _lastInside && down == _lastDown) return;
        if (!inside && !_lastInside) { _lastCursor = pt; return; }

        _lastCursor = pt;
        _lastInside = inside;
        _lastDown = down;
        SendMouse(pt, inside, down);
    }

    private void SendMouse(Native.POINT pt, bool inside, bool down)
    {
        var b = ScreenBounds;
        double nx = Math.Clamp((pt.X - b.Left) / (double)Math.Max(1, b.Width), 0, 1);
        double ny = Math.Clamp((pt.Y - b.Top) / (double)Math.Max(1, b.Height), 0, 1);
        try
        {
            _web?.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "mouse", nx, ny, inside, down }));
        }
        catch { /* önemli değil */ }
    }

    // ---------- Web duvar kağıdı (WebView2) ----------

    private async void LoadWeb(LibraryItem item)
    {
        int token = _token;
        try
        {
            var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Black };
            _web = web;
            _root.Children.Add(web);

            var env = await WebEnv.GetAsync();
            await web.EnsureCoreWebView2Async(env);
            if (token != _token || _web != web) return; // bu arada başka içerik seçildi

            var cs = web.CoreWebView2.Settings;
            cs.AreDefaultContextMenusEnabled = false;
            cs.AreDevToolsEnabled = false;
            cs.IsStatusBarEnabled = false;
            cs.IsZoomControlEnabled = false;
            web.CoreWebView2.IsMuted = _masterMuted;
            // Masaüstündeki bir sayfa açılır pencere ya da izin sorusu (kamera, konum...) açamasın
            web.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;
            web.CoreWebView2.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            cs.AreDefaultScriptDialogsEnabled = false;
            WebEnv.MapHost(web.CoreWebView2);
            await web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(MouseBridgeScript);
            if (token != _token || _web != web) return;

            web.CoreWebView2.NavigationCompleted += (_, _) =>
            {
                if (_web != web || Item == null) return;
                _webReady = true;
                // Sayfa yüklenirken yapılan değişiklikler (sürgü, duraklatma) adresteki ilk değerlerden
                // yenidir: hazır olur olmaz güncel hali gönder ki kaybolmasın.
                if (Item.Kind == WallpaperKind.Scene) PostProps(Item);
                else if (IsMediaKind(Item.Kind)) PostPlayer(Item);
                UpdateMouseTimer();
            };
            web.CoreWebView2.WebMessageReceived += (_, e) =>
            {
                // Oynatıcı sayfası: {type:'opened',w,h} ya da {type:'error',message}
                try
                {
                    using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                    var r = doc.RootElement;
                    string type = r.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                    if (type == "opened")
                        Log.Write($"Oynatıcı açtı: {Item?.Title} ({r.GetProperty("w")}x{r.GetProperty("h")}) {DeviceName}");
                    else if (type == "error")
                        Failed?.Invoke(r.TryGetProperty("message", out var m) ? m.GetString() ?? "Medya açılamadı" : "Medya açılamadı");
                }
                catch { /* bilinmeyen mesaj */ }
            };

            string url;
            if (IsMediaKind(item.Kind))
            {
                // Dosyanın klasörü sanal ada eşlenir: büyük videolar parça parça (Range) okunur.
                string dir = Path.GetDirectoryName(item.Path)!;
                web.CoreWebView2.SetVirtualHostNameToFolderMapping(WebEnv.FileHost, dir, CoreWebView2HostResourceAccessKind.Allow);
                url = WebEnv.PlayerUrl + "#" + Uri.EscapeDataString(BuildPlayerJson(item));
            }
            else if (item.Kind == WallpaperKind.Scene)
            {
                if (SceneCatalog.Find(item.SceneId) == null) { Failed?.Invoke("Sahne bulunamadı: " + item.SceneId); return; }
                // İlk özellikler adreste de gider: sayfa daha ilk karede doğru renkle açılır.
                url = WebEnv.SceneUrl(item.SceneId!) + "#" + Uri.EscapeDataString(BuildPropsJson(item));
            }
            else
            {
                url = item.IsUrl ? item.Path : new Uri(item.Path).AbsoluteUri;
            }
            web.CoreWebView2.Navigate(url);

            if (State == PlayState.Paused && !IsMediaKind(item.Kind)) SuspendWeb();
        }
        catch (Exception ex)
        {
            if (token != _token) return; // iptal edilmiş yükleme, hata değil
            Failed?.Invoke("Web duvar kağıdı açılamadı: " + ex.Message +
                           "\nWebView2 Runtime kurulu olmalı.");
        }
    }

    private async void SuspendWeb()
    {
        var w = _web;
        if (w?.CoreWebView2 == null) return;
        int gen = ++_suspendGen;
        try
        {
            w.Visibility = Visibility.Hidden;       // TrySuspend için gizli olmalı
            await w.CoreWebView2.TrySuspendAsync();
            // Beklerken "devam" geldiyse askıya alma ondan sonra tamamlanmış olabilir:
            // görünür ama donmuş bir duvar kağıdı kalmasın.
            if (gen != _suspendGen && _web == w && State == PlayState.Playing) ResumeCore(w);
        }
        catch { /* önemli değil */ }
    }

    private void ResumeWeb()
    {
        var w = _web;
        if (w?.CoreWebView2 == null) return;
        _suspendGen++;
        ResumeCore(w);
    }

    private static void ResumeCore(WebView2 w)
    {
        try
        {
            w.CoreWebView2.Resume();
            w.Visibility = Visibility.Visible;
        }
        catch { /* önemli değil */ }
    }

    private void DisposeWeb()
    {
        _webReady = false;
        if (_web == null) return;
        try
        {
            _root.Children.Remove(_web);
            _web.Dispose(); // WebView2 süreçleri kapanır, RAM geri gelir
        }
        catch { /* önemli değil */ }
        _web = null;
    }
}
