using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace LiveWall;

/// <summary>
/// Ana pencere: içinde sadece WebView2 var. Arayüz web/ui altındaki HTML/JS ile çizilir;
/// bu sınıf arayüz ile uygulama motoru (App, Library, WallpaperWindow) arasındaki köprüdür.
/// </summary>
public partial class MainWindow : Window
{
    private const string ThumbHost = "thumb.livewall";
    private const string MediaHost = "media.livewall";
    private const long MaxRangeChunk = 4 * 1024 * 1024;

    private static readonly Dictionary<string, string> Mime = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = "video/mp4", [".m4v"] = "video/mp4", [".mov"] = "video/quicktime",
        [".webm"] = "video/webm", [".mkv"] = "video/x-matroska", [".avi"] = "video/x-msvideo",
        [".wmv"] = "video/x-ms-wmv", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg",
        [".png"] = "image/png", [".bmp"] = "image/bmp", [".gif"] = "image/gif", [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml", [".html"] = "text/html", [".htm"] = "text/html",
        [".css"] = "text/css", [".js"] = "text/javascript", [".mjs"] = "text/javascript",
        [".json"] = "application/json", [".mp3"] = "audio/mpeg", [".ogg"] = "audio/ogg",
        [".wav"] = "audio/wav", [".woff2"] = "font/woff2", [".woff"] = "font/woff", [".ttf"] = "font/ttf",
        [".glb"] = "model/gltf-binary", [".gltf"] = "model/gltf+json"
    };

    private readonly App _app = (App)Application.Current;
    private readonly ConcurrentDictionary<string, byte[]> _thumbCache = new();
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private CoreWebView2? _core;
    private string _lastStatus = "";
    private bool _closed;

    public MainWindow()
    {
        InitializeComponent();
        Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 6, 7, 13);

        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); Library.Save(); };

        SourceInitialized += (_, _) =>
        {
            ApplyWindowTheme();
            // Çerçevesiz pencere büyütülünce varsayılan olarak tüm monitörü kaplar ve görev çubuğunun altına
            // girer (alt çubuk görünmez). Büyütme boyutu monitörün çalışma alanıyla sınırlanır.
            System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle)
                ?.AddHook(MaxSizeHook);
        };
        StateChanged += (_, _) =>
        {
            Post(new JsonObject { ["type"] = "window", ["maximized"] = WindowState == WindowState.Maximized });
        };
        Loaded += async (_, _) => await InitWebAsync();
        _app.StatusChanged += OnStatusChanged;
        SteamWorkshop.Imported += OnSteamImported;
        _app.WallpaperFailed += OnWallpaperFailed;
    }

    private void ApplyWindowTheme()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int dark = 1;
        Native.DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE
        int round = 2;
        Native.DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));  // DWMWA_WINDOW_CORNER_PREFERENCE = yuvarlak
    }

    private const int WM_GETMINMAXINFO = 0x0024;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MINMAXINFO { public POINT Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }

    private static IntPtr MaxSizeHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_GETMINMAXINFO) return IntPtr.Zero;
        IntPtr mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (mon == IntPtr.Zero || !Native.GetMonitorInfo(mon, ref mi)) return IntPtr.Zero;
        var mmi = System.Runtime.InteropServices.Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var work = mi.rcWork; var full = mi.rcMonitor;
        mmi.MaxPosition = new POINT { X = work.Left - full.Left, Y = work.Top - full.Top };
        mmi.MaxSize = new POINT { X = work.Right - work.Left, Y = work.Bottom - work.Top };
        // Görev çubuğu otomatik gizliyse alttan 1 piksel bırak: yoksa görev çubuğu hiç açılamaz.
        if (work.Bottom == full.Bottom && work.Top == full.Top && work.Left == full.Left && work.Right == full.Right)
            mmi.MaxSize.Y -= 1;
        System.Runtime.InteropServices.Marshal.StructureToPtr(mmi, lParam, true);
        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _app.StatusChanged -= OnStatusChanged;
        SteamWorkshop.Imported -= OnSteamImported;
        _app.WallpaperFailed -= OnWallpaperFailed;
        if (_saveTimer.IsEnabled)
        {
            _saveTimer.Stop();
            Library.Save();
        }
        _thumbCache.Clear();
        DisposeSteamView();
        try { Web.Dispose(); } catch { /* önemli değil */ }
        _core = null;
        base.OnClosed(e);
    }

    // ---------- WebView2 kurulumu ----------

    private async Task InitWebAsync()
    {
        try
        {
            var env = await WebEnv.GetAsync();
            await Web.EnsureCoreWebView2Async(env);
            if (_closed) return;

            var core = Web.CoreWebView2;
            _core = core;

            var s = core.Settings;
            s.AreDefaultContextMenusEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.IsPinchZoomEnabled = false;
            s.IsSwipeNavigationEnabled = false;
            s.AreDevToolsEnabled = Environment.GetEnvironmentVariable("LIVEWALL_DEVTOOLS") == "1";
            s.IsNonClientRegionSupportEnabled = true; // CSS "app-region: drag" ile başlık çubuğu

            WebEnv.MapHost(core);
            core.AddWebResourceRequestedFilter("https://" + ThumbHost + "/*", CoreWebView2WebResourceContext.All);
            core.AddWebResourceRequestedFilter("https://" + MediaHost + "/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnResourceRequested;
            core.WebMessageReceived += OnMessage;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) =>
            {
                // Arayüze sürüklenen dosya sayfanın yerine açılmasın.
                if (!e.Uri.StartsWith(WebEnv.Origin, StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
            };

            core.Navigate(WebEnv.Origin + "ui/index.html");
        }
        catch (Exception ex)
        {
            Log.Write("Arayüz açılamadı: " + ex);
            MessageBox.Show(this,
                "Arayüz açılamadı. Microsoft Edge WebView2 Runtime kurulu olmalı.\n\n" + ex.Message,
                "LiveWall", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ---------- JS'e mesaj ----------

    private void Post(JsonObject msg)
    {
        if (_core == null || _closed) return;
        try { _core.PostWebMessageAsJson(msg.ToJsonString()); }
        catch (Exception ex) { Log.Write("Arayüze mesaj gönderilemedi: " + ex.Message); }
    }

    private void Toast(string text, string kind = "info") =>
        Post(new JsonObject { ["type"] = "toast", ["text"] = text, ["kind"] = kind });

    private void PushState() => Post(new JsonObject { ["type"] = "state", ["data"] = BuildState() });

    private void OnWallpaperFailed(string msg) => Toast(msg, "error");

    private void OnStatusChanged()
    {
        var status = BuildStatus();
        string json = status.ToJsonString();
        if (json == _lastStatus) return; // her 2 saniyede bir aynı şeyi yollama
        _lastStatus = json;
        Post(new JsonObject { ["type"] = "status", ["data"] = status });
    }

    private JsonObject BuildStatus()
    {
        var active = new JsonObject();
        foreach (var kv in _app.ActiveMap())
            active[kv.Key] = new JsonArray(kv.Value.Select(v => (JsonNode)v).ToArray());

        var assignments = new JsonObject();
        foreach (var kv in _app.Config.Assignments) assignments[kv.Key] = kv.Value;

        return new JsonObject
        {
            ["paused"] = _app.UserPaused,
            ["music"] = _app.Music.ToJson(),
            ["summary"] = _app.StatusSummary(),
            ["active"] = active,
            ["assignments"] = assignments
        };
    }

    private static string Lower(Enum e) => e.ToString().ToLowerInvariant();

    private JsonObject BuildState()
    {
        var items = new JsonArray();
        foreach (var it in Library.Items)
        {
            items.Add(new JsonObject
            {
                ["id"] = it.Id,
                ["title"] = it.Title,
                ["kind"] = Lower(it.Kind),
                ["path"] = it.Path,
                ["isUrl"] = it.IsUrl,
                ["ext"] = it.Kind == WallpaperKind.Scene || it.IsUrl ? "" : Path.GetExtension(it.Path).ToLowerInvariant(),
                ["exists"] = it.Kind == WallpaperKind.Scene || it.IsUrl || File.Exists(it.Path),
                ["stretch"] = Lower(it.Stretch),
                ["volume"] = it.Volume,
                ["speed"] = it.Speed,
                ["added"] = new DateTimeOffset(it.Added).ToUnixTimeMilliseconds(),
                ["sceneId"] = it.SceneId,
                ["props"] = JsonSerializer.SerializeToNode(it.Props),
                ["credit"] = it.Credit,
                ["source"] = it.SourceUrl
            });
        }

        var playlists = new JsonArray();
        foreach (var p in Library.Playlists)
        {
            playlists.Add(new JsonObject
            {
                ["id"] = p.Id,
                ["name"] = p.Name,
                ["itemIds"] = new JsonArray(p.ItemIds.Select(x => (JsonNode)x).ToArray()),
                ["interval"] = p.IntervalMinutes,
                ["shuffle"] = p.Shuffle
            });
        }

        var scenes = new JsonArray();
        foreach (var sc in SceneCatalog.All) scenes.Add(JsonNode.Parse(sc.Manifest.ToJsonString()));

        var screens = new JsonArray();
        int n = 1;
        foreach (var (device, label) in _app.GetScreens())
            screens.Add(new JsonObject { ["device"] = device, ["label"] = label, ["index"] = n++ });

        var c = _app.Config;
        var settings = new JsonObject
        {
            ["muted"] = c.Muted,
            ["volume"] = c.Volume,
            ["onFullscreen"] = Lower(c.OnFullscreen),
            ["onMaximized"] = Lower(c.OnMaximized),
            ["onFocused"] = Lower(c.OnFocused),
            ["onBattery"] = Lower(c.OnBattery),
            ["mouse"] = c.MouseInteraction,
            ["fps"] = c.FpsLimit,
            ["reducedMotion"] = c.ReducedMotion,
            ["autostart"] = App.IsAutoStartEnabled()
        };

        return new JsonObject
        {
            ["items"] = items,
            ["playlists"] = playlists,
            ["scenes"] = scenes,
            ["screens"] = screens,
            ["settings"] = settings,
            ["status"] = BuildStatus(),
            ["maximized"] = WindowState == WindowState.Maximized,
            ["steam"] = new JsonObject
            {
                ["installed"] = SteamWorkshop.IsWallpaperEngineInstalled(),
            },
            ["version"] = "1.1"
        };
    }

    private void QueueSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    // ---------- JS'ten mesaj ----------

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement m;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            m = doc.RootElement.Clone();
        }
        catch { return; }

        string type = Str(m, "type") ?? "";
        try
        {
            switch (type)
            {
                case "ready": PushState(); break;
                case "win": OnWindowCommand(Str(m, "action")); break;
                case "resize": StartResize(Int(m, "dir") ?? 0); break;
                case "apply": OnApply(m); break;
                case "remove": OnRemove(Str(m, "id")); break;
                case "update": OnUpdate(m); break;
                case "addFiles": OnAddFiles(); break;
                case "drop": OnDropFiles(e); break;
                case "addUrl": OnAddUrl(Str(m, "url")); break;
                case "addScene": OnAddScene(m); break;
                case "plCreate": OnPlaylistCreate(m); break;
                case "plUpdate": OnPlaylistUpdate(m); break;
                case "plDelete": OnPlaylistDelete(Str(m, "id")); break;
                case "setting": OnSetting(m); break;
                case "pause": _app.TogglePause(); break;
                case "music": OnMusic(m); break;
                case "steamView": OnSteamView(m); break;
                case "steamNav": OnSteamNav(Str(m, "action")); break;
                case "steamImport": OnSteamImport(Str(m, "id")); break;
                case "openSource": OpenSource(Str(m, "id")); break;
                case "next": _app.NextWallpaper(); OnStatusChanged(); break;
                case "openFolder": OpenFolder(); break;
                case "openLog": OpenLog(); break;
                case "reveal": Reveal(Str(m, "id")); break;
                case "exit": _app.ExitApp(); break;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Arayüz komutu başarısız ({type}): {ex}");
            Toast("İşlem tamamlanamadı: " + ex.Message, "error");
        }
    }

    private static string? Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? (int)Math.Round(v.GetDouble()) : null;

    private static double? Num(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static bool? Bool(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.GetBoolean() : null;

    // ---------- Pencere ----------

    private void OnWindowCommand(string? action)
    {
        switch (action)
        {
            case "min": WindowState = WindowState.Minimized; break;
            case "max":
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                break;
            case "close": Close(); break;
        }
    }

    /// <summary>Kenardan boyutlandırma: Windows'un kendi boyutlandırma döngüsünü başlatır (1..8 = WMSZ_*).</summary>
    private void StartResize(int dir)
    {
        if (dir < 1 || dir > 8 || WindowState == WindowState.Maximized) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.ReleaseCapture();
        Native.SendMessage(hwnd, Native.WM_SYSCOMMAND, new IntPtr(Native.SC_SIZE + dir), IntPtr.Zero);
    }

    // ---------- Duvar kağıdı işlemleri ----------

    private void OnApply(JsonElement m)
    {
        string? target = Str(m, "target");
        if (target == null) return;
        string? device = Str(m, "device");

        if (target.StartsWith("p:"))
        {
            var pl = Library.FindPlaylist(target.Substring(2));
            if (pl == null) return;
            if (pl.ItemIds.Count == 0)
            {
                Toast("Bu liste boş. Önce Yüklü sekmesinden listeye duvar kağıdı ekle.", "warn");
                return;
            }
            _app.Apply(device, target);
            Toast("“" + pl.Name + "” listesi oynatılıyor", "ok");
        }
        else
        {
            var it = Library.Find(target.StartsWith("i:") ? target.Substring(2) : target);
            if (it == null) return;
            _app.Apply(device, "i:" + it.Id);
            Toast("“" + it.Title + "” masaüstüne uygulandı", "ok");
        }
        OnStatusChanged();
    }

    private void OnRemove(string? id)
    {
        var it = Library.Find(id);
        if (it == null) return;
        Library.Remove(it);
        _app.OnItemRemoved(it.Id);
        _thumbCache.TryRemove(it.Id, out _);
        PushState();
        Toast("“" + it.Title + "” kütüphaneden kaldırıldı");
    }

    private void OnUpdate(JsonElement m)
    {
        var it = Library.Find(Str(m, "id"));
        if (it == null) return;

        if (Str(m, "title") is { } title && title.Trim().Length > 0) it.Title = title.Trim();
        if (Str(m, "stretch") is { } st && Enum.TryParse<StretchMode>(st, true, out var mode)) it.Stretch = mode;
        if (Num(m, "volume") is { } vol) it.Volume = (int)Math.Clamp(Math.Round(vol), 0, 100);
        if (Num(m, "speed") is { } sp) it.Speed = Math.Clamp(Math.Round(sp * 20) / 20.0, 0.25, 2.0);
        if (m.TryGetProperty("props", out var props) && props.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in props.EnumerateObject())
                it.Props[p.Name] = p.Value.Clone();
        }

        QueueSave();
        _app.RefreshItem(it);
    }

    private void OnAddFiles()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Duvar kağıdı ekle",
            Multiselect = true,
            Filter = "Video, resim ve HTML|*.mp4;*.m4v;*.mov;*.mkv;*.webm;*.jpg;*.jpeg;*.png;*.bmp;*.html;*.htm"
        };
        if (dlg.ShowDialog(this) == true) AddPaths(dlg.FileNames);
    }

    private void OnDropFiles(CoreWebView2WebMessageReceivedEventArgs e)
    {
        var paths = new List<string>();
        if (e.AdditionalObjects != null)
        {
            foreach (var o in e.AdditionalObjects)
                if (o is CoreWebView2File f) paths.Add(f.Path);
        }
        AddPaths(paths);
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        LibraryItem? last = null;
        int added = 0, skipped = 0;
        foreach (var p in paths)
        {
            var item = Library.Add(p);
            if (item == null) { skipped++; continue; }
            last = item;
            added++;
        }

        PushState();
        if (last != null) Post(new JsonObject { ["type"] = "added", ["id"] = last.Id });
        if (added > 0) Toast(added == 1 ? "“" + last!.Title + "” eklendi" : added + " duvar kağıdı eklendi", "ok");
        if (skipped > 0)
            Toast(skipped + " dosya eklenmedi: desteklenen türler video (mp4, webm…), resim (jpg, png) ve html.", "warn");
    }

    private void OnAddUrl(string? url)
    {
        var item = string.IsNullOrWhiteSpace(url) ? null : Library.AddUrl(url.Trim());
        if (item == null)
        {
            Toast("Adres http:// ya da https:// ile başlamalı.", "error");
            return;
        }
        PushState();
        Post(new JsonObject { ["type"] = "added", ["id"] = item.Id });
        Toast("“" + item.Title + "” eklendi", "ok");
    }

    private void OnAddScene(JsonElement m)
    {
        var item = Library.AddScene(Str(m, "sceneId") ?? "");
        if (item == null) return;
        if (Bool(m, "apply") == true)
        {
            _app.Apply(Str(m, "device"), "i:" + item.Id);
            Toast("“" + item.Title + "” masaüstüne uygulandı", "ok");
        }
        else
        {
            Toast("“" + item.Title + "” kütüphaneye eklendi", "ok");
        }
        PushState();
        Post(new JsonObject { ["type"] = "added", ["id"] = item.Id, ["quiet"] = true });
    }

    // ---------- Oynatma listeleri ----------

    private void OnPlaylistCreate(JsonElement m)
    {
        string? given = Str(m, "name")?.Trim();
        var p = new Playlist { Name = string.IsNullOrEmpty(given) ? "Liste " + (Library.Playlists.Count + 1) : given };
        if (Str(m, "itemId") is { } itemId && Library.Find(itemId) != null) p.ItemIds.Add(itemId);
        Library.Playlists.Add(p);
        Library.Save();
        PushState();
        Post(new JsonObject { ["type"] = "plCreated", ["id"] = p.Id });
    }

    private void OnPlaylistUpdate(JsonElement m)
    {
        var p = Library.FindPlaylist(Str(m, "id"));
        if (p == null) return;

        if (Str(m, "name")?.Trim() is { Length: > 0 } name) p.Name = name;   // boş ad: eskisi kalır
        if (Int(m, "interval") is { } iv)
        {
            p.IntervalMinutes = Math.Clamp(iv, 1, 1440);
            _app.OnPlaylistIntervalChanged();   // yeni süre hemen geçerli olsun
        }
        bool itemsChanged = false;
        if (Bool(m, "shuffle") is { } sh) { p.Shuffle = sh; itemsChanged = true; }
        if (Str(m, "addItem") is { } add && Library.Find(add) != null && !p.ItemIds.Contains(add))
        {
            p.ItemIds.Add(add);
            itemsChanged = true;
            Toast("“" + p.Name + "” listesine eklendi", "ok");
        }
        if (m.TryGetProperty("itemIds", out var ids) && ids.ValueKind == JsonValueKind.Array)
        {
            p.ItemIds = ids.EnumerateArray()
                .Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString()!)
                .Where(x => Library.Find(x) != null)
                .Distinct().ToList();
            itemsChanged = true;
        }

        Library.Save();
        if (itemsChanged) _app.OnPlaylistItemsChanged();
        PushState();
    }

    private void OnPlaylistDelete(string? id)
    {
        var p = Library.FindPlaylist(id);
        if (p == null) return;
        Library.Playlists.Remove(p);
        Library.Save();
        _app.OnPlaylistDeleted(p.Id);
        PushState();
        Toast("“" + p.Name + "” silindi");
    }

    // ---------- Ayarlar ----------

    private void OnSetting(JsonElement m)
    {
        var c = _app.Config;
        // Değer türü yanlışsa (bozuk mesaj) ayar değişmez; istisna fırlatıp kullanıcıya .NET hatası göstermez.
        bool? b = Bool(m, "value");
        double? n = Num(m, "value");
        PerfAction? perf = Enum.TryParse<PerfAction>(Str(m, "value"), true, out var a) && Enum.IsDefined(a) ? a : null;

        switch (Str(m, "key"))
        {
            case "muted" when b is { } x: c.Muted = x; break;
            case "volume" when n is { } x: c.Volume = Math.Clamp(x, 0, 1); break;
            case "onFullscreen" when perf is { } x: c.OnFullscreen = x; break;
            case "onMaximized" when perf is { } x: c.OnMaximized = x; break;
            case "onFocused" when perf is { } x: c.OnFocused = x; break;
            case "onBattery" when perf is { } x: c.OnBattery = x; break;
            case "mouse" when b is { } x: c.MouseInteraction = x; break;
            case "fps" when n is { } x: c.FpsLimit = Math.Clamp((int)x, 10, 240); break;
            case "reducedMotion" when b is { } x: c.ReducedMotion = x; break;
            case "autostart" when b is { } x: App.SetAutoStart(x); return;
            default: return;
        }
        _app.SettingsChanged();
    }

    private void OnMusic(JsonElement m)
    {
        var mu = _app.Music;
        switch (Str(m, "action"))
        {
            case "toggle": mu.Toggle(); break;
            case "playpause": mu.PlayPause(); break;
            case "next": mu.Next(); break;
            case "prev": mu.Prev(); break;
            case "play": mu.Play(Int(m, "index") ?? 0); break;
            case "volume": if (Num(m, "value") is { } v) mu.SetVolume(v); break;
            case "shuffle": if (Bool(m, "value") is { } s) mu.SetShuffle(s); break;
            case "pauseFullscreen": if (Bool(m, "value") is { } p) mu.SetPauseFullscreen(p); break;
        }
        OnStatusChanged();
    }

    private static void OpenFolder()
    {
        string dir = Path.GetDirectoryName(Log.FilePath)!;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
    }

    private static void OpenLog()
    {
        Log.Write("Günlük dosyası açıldı.");
        Process.Start(new ProcessStartInfo(Log.FilePath) { UseShellExecute = true });
    }

    // ---------- Çevrimiçi kütüphane ----------

    private void OnSteamImport(string? id)
    {
        var (added, unsupported) = SteamWorkshop.Import(id != null && SteamWorkshop.IsValidId(id) ? new[] { id } : null);
        PushState();
        if (added > 0) Toast(added == 1 ? "Steam Atölyesi'nden kütüphaneye eklendi" : $"{added} Atölye öğesi kütüphaneye eklendi", "ok");
        else if (id != null && unsupported > 0) Toast("Bu öğe Wallpaper Engine'e özel sahne türünde; LiveWall oynatamıyor.", "error");
        else if (id != null) Toast("Steam henüz indirmedi. Abone olduktan sonra birkaç saniye bekle.", "info");
        else Toast(unsupported > 0 ? $"Yeni öğe yok ({unsupported} öğe desteklenmeyen türde)." : "İçe aktarılacak yeni öğe yok.", "info");
        Post(new JsonObject { ["type"] = "steamImported" });
    }

    private void OnSteamImported(int added)
    {
        PushState();
        Toast(added == 1 ? "Abone olduğun Atölye öğesi kütüphaneye eklendi" : $"{added} Atölye öğesi kütüphaneye eklendi", "ok");
        Post(new JsonObject { ["type"] = "steamImported" });
    }

    private static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    private static void OpenSource(string? id)
    {
        var it = Library.Find(id);
        if (it == null || SteamWorkshop.IdOf(it) is not { } sid) return;
        OpenUrl(SteamWorkshop.PageUrl(sid));
    }

    private static void Reveal(string? id)
    {
        var it = Library.Find(id);
        if (it == null || it.IsUrl || it.Kind == WallpaperKind.Scene || !File.Exists(it.Path)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + it.Path + "\"") { UseShellExecute = true });
    }

    // ---------- Küçük resim ve medya sunucusu ----------

    private async void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var core = _core;
        if (core == null) return;

        Uri uri;
        try { uri = new Uri(e.Request.Uri); } catch { return; }

        var deferral = e.GetDeferral();
        try
        {
            if (uri.Host.Equals(ThumbHost, StringComparison.OrdinalIgnoreCase))
            {
                string id = uri.AbsolutePath.Trim('/');
                byte[]? png = await Task.Run(() => GetThumbnail(id));
                e.Response = png == null
                    ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
                    : core.Environment.CreateWebResourceResponse(new MemoryStream(png), 200, "OK",
                        "Content-Type: image/png\r\nCache-Control: max-age=600\r\nAccess-Control-Allow-Origin: *");
            }
            else if (uri.Host.Equals(MediaHost, StringComparison.OrdinalIgnoreCase))
            {
                string? range = e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : null;
                var res = await Task.Run(() => ReadMedia(uri, range));
                e.Response = res == null
                    ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
                    : core.Environment.CreateWebResourceResponse(res.Value.Body, res.Value.Status,
                        res.Value.Status == 206 ? "Partial Content" : "OK", res.Value.Headers);
            }
        }
        catch (Exception ex)
        {
            Log.Write("Kaynak sunulamadı: " + uri + " (" + ex.Message + ")");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private byte[]? GetThumbnail(string id)
    {
        if (_thumbCache.TryGetValue(id, out var cached)) return cached;
        var it = Library.Find(id);
        if (it == null || it.IsUrl || it.Kind == WallpaperKind.Scene || !File.Exists(it.Path)) return null;

        var bmp = ShellThumbnail.Get(it.Path, 640, 360);
        if (bmp == null) return null;

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        var bytes = ms.ToArray();
        _thumbCache[id] = bytes;
        return bytes;
    }

    /// <summary>
    /// https://media.livewall/&lt;id&gt;[/göreli/yol]: kütüphanedeki dosyayı sunar.
    /// Video için Range isteklerini 4 MB'lık parçalarla yanıtlar (hover önizlemesi RAM yemesin).
    /// HTML duvar kağıtlarında göreli yollar dosyanın klasöründen çözülür (klasör dışına çıkılamaz).
    /// </summary>
    private static (Stream Body, int Status, string Headers)? ReadMedia(Uri uri, string? range)
    {
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        var it = Library.Find(parts[0]);
        if (it == null || it.IsUrl || it.Kind == WallpaperKind.Scene) return null;

        string file = it.Path;
        if (parts.Length > 1)
        {
            if (it.Kind != WallpaperKind.Web) return null;
            string dir = Path.GetDirectoryName(Path.GetFullPath(it.Path))! + Path.DirectorySeparatorChar;
            string rel = Uri.UnescapeDataString(string.Join('/', parts.Skip(1)));
            file = Path.GetFullPath(Path.Combine(dir, rel));
            if (!file.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return null;
        }
        if (!File.Exists(file)) return null;

        string type = Mime.TryGetValue(Path.GetExtension(file), out var t) ? t : "application/octet-stream";
        var fi = new FileInfo(file);
        long length = fi.Length;

        if (range != null && range.StartsWith("bytes=") && length > 0)
        {
            var spec = range.Substring(6).Split(',')[0].Split('-');
            long start = 0, end = length - 1;
            if (spec[0].Length > 0) long.TryParse(spec[0], out start);
            else if (spec.Length > 1 && long.TryParse(spec[1], out long suffix)) start = Math.Max(0, length - suffix);
            if (spec[0].Length > 0 && spec.Length > 1 && spec[1].Length > 0) long.TryParse(spec[1], out end);
            end = Math.Min(end, length - 1);
            if (start > end || start >= length)
                return (new MemoryStream(), 416, $"Content-Range: bytes */{length}");
            end = Math.Min(end, start + MaxRangeChunk - 1);

            var buf = new byte[end - start + 1];
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                fs.Seek(start, SeekOrigin.Begin);
                int read = 0;
                while (read < buf.Length)
                {
                    int r = fs.Read(buf, read, buf.Length - read);
                    if (r <= 0) break;
                    read += r;
                }
            }
            return (new MemoryStream(buf), 206,
                $"Content-Type: {type}\r\nAccept-Ranges: bytes\r\nContent-Length: {buf.Length}\r\n" +
                $"Content-Range: bytes {start}-{end}/{length}");
        }

        var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return (stream, 200, $"Content-Type: {type}\r\nAccept-Ranges: bytes\r\nContent-Length: {length}");
    }
}
