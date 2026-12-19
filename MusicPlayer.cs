using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace LiveWall;

/// <summary>
/// Arka plan müziği: uygulamayla gelen kamu malı klasik kayıtlar (web/music/*.ogg).
/// Kayıtlar Ogg Vorbis; Windows'un kendi oynatıcısı bunları açamadığı için çalma işi, ortak
/// tarayıcı sürecini kullanan görünmez bir WebView2 denetleyicisine yaptırılır. Denetleyici sadece
/// müzik açıkken vardır; kapatılınca süreci ve belleği bırakılır. Ana pencere kapansa da çalmaya devam eder.
/// </summary>
internal sealed class MusicPlayer
{
    public sealed record Track(string File, string Title, string Composer, string Performer, string License);

    public static readonly Track[] Tracks =
    {
        new("satie-gymnopedie-1.ogg", "Gymnopédie No. 1", "Erik Satie", "Robin Alciatore", "Kamu malı"),
        new("chopin-nocturne-op9-2.ogg", "Noktürn Op. 9 No. 2", "Frédéric Chopin", "Musopen", "Kamu malı"),
        new("bach-prelude-c-bwv846.ogg", "Prelüd Do majör, BWV 846", "Johann Sebastian Bach", "Kimiko Ishizaka", "CC0"),
        new("beethoven-moonlight-1.ogg", "Ay Işığı Sonatı, 1. bölüm", "Ludwig van Beethoven", "Musopen", "Kamu malı"),
    };

    private static readonly Random Rng = new();
    private readonly Settings _cfg;
    private System.Windows.Window? _hostWindow;
    private CoreWebView2Controller? _ctl;
    private bool _ready;
    private bool _starting;
    private int _gen;          // her kapatma artırır: yarıda kalan başlatma eskimiş sayılır
    private bool _suspended;   // tam ekran / duvar kağıdı duraklatması (otomatik)
    private bool _userPaused;  // kullanıcı müziği duraklattı (kapatmadan)

    /// <summary>Şu an çalmaması gerekiyor mu (otomatik ya da kullanıcı duraklatması).</summary>
    private bool Held => _suspended || _userPaused;
    public bool UserPaused => _userPaused;

    public bool Playing { get; private set; }
    public event Action? Changed;

    public MusicPlayer(Settings cfg) => _cfg = cfg;

    public int Index => Math.Clamp(_cfg.MusicTrack, 0, Tracks.Length - 1);

    public JsonObject ToJson()
    {
        var tracks = new JsonArray();
        foreach (var t in Tracks)
            tracks.Add(new JsonObject
            {
                ["title"] = t.Title, ["composer"] = t.Composer,
                ["performer"] = t.Performer, ["license"] = t.License
            });
        return new JsonObject
        {
            ["on"] = _cfg.MusicOn,
            ["playing"] = Playing,
            ["paused"] = _userPaused,
            ["index"] = Index,
            ["volume"] = _cfg.MusicVolume,
            ["shuffle"] = _cfg.MusicShuffle,
            ["pauseFullscreen"] = _cfg.MusicPauseFullscreen,
            ["tracks"] = tracks
        };
    }

    /// <summary>Uygulama açılışında: ayar açıksa çalmaya başla.</summary>
    public void Init()
    {
        if (_cfg.MusicOn) Ensure();
    }

    public void SetOn(bool on)
    {
        _cfg.MusicOn = on;
        _cfg.Save();
        if (on) { _userPaused = false; Ensure(); } else Shutdown();
        Changed?.Invoke();
    }

    public void Toggle() => SetOn(!_cfg.MusicOn);

    /// <summary>Çal/duraklat: müzik kapalıysa açar; açıksa çalmayı keser ya da kaldığı yerden sürdürür.</summary>
    public void PlayPause()
    {
        if (!_cfg.MusicOn) { _userPaused = false; SetOn(true); return; }
        _userPaused = !_userPaused;
        Send(new { cmd = Held ? "pause" : "play" });
        Changed?.Invoke();
    }

    public void Play(int index)
    {
        _cfg.MusicTrack = ((index % Tracks.Length) + Tracks.Length) % Tracks.Length;
        _cfg.Save();
        _userPaused = false;   // parça seçmek "çal" demektir
        if (!_cfg.MusicOn) { SetOn(true); return; }
        Send(LoadMessage(play: !Held));
        Changed?.Invoke();
    }

    public void Next()
    {
        if (_cfg.MusicShuffle && Tracks.Length > 1)
        {
            int n;
            do n = Rng.Next(Tracks.Length); while (n == Index);
            Play(n);
        }
        else Play(Index + 1);
    }

    public void Prev() => Play(Index - 1);

    public void SetVolume(double v)
    {
        _cfg.MusicVolume = Math.Clamp(v, 0, 1);
        _cfg.Save();
        Send(new { cmd = "volume", volume = _cfg.MusicVolume });
    }

    public void SetShuffle(bool v) { _cfg.MusicShuffle = v; _cfg.Save(); Changed?.Invoke(); }

    public void SetPauseFullscreen(bool v) { _cfg.MusicPauseFullscreen = v; _cfg.Save(); Changed?.Invoke(); }

    /// <summary>Performans kuralları çağırır: tam ekran oyun ya da kullanıcı duraklatması.</summary>
    public void SetSuspended(bool suspended)
    {
        if (suspended == _suspended) return;
        _suspended = suspended;
        if (_userPaused) return;   // kullanıcı zaten duraklatmış: otomatik devam ettirme
        Send(new { cmd = suspended ? "pause" : "play" });
    }

    public void Shutdown()
    {
        _gen++;
        _ready = false;
        Playing = false;
        try { _ctl?.Close(); } catch { /* önemli değil */ }
        _ctl = null;
        _hostWindow?.Close();
        _hostWindow = null;
    }

    // ---------- İç işler ----------

    private object LoadMessage(bool play) => new
    {
        cmd = "load",
        src = WebEnv.Origin + "music/" + Uri.EscapeDataString(Tracks[Index].File),
        volume = _cfg.MusicVolume,
        play
    };

    private void Send(object msg)
    {
        if (!_ready || _ctl == null) return;
        try { _ctl.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(msg)); }
        catch (Exception ex) { Log.Write("Müzik komutu gönderilemedi: " + ex.Message); }
    }

    private async void Ensure()
    {
        if (_ctl != null || _starting) return;
        _starting = true;
        int gen = _gen;
        // Denetleyicinin bir pencere tutamacına ihtiyacı var; hiç gösterilmeyen bir pencere yeterli.
        // Pencere başlatma bitene kadar yerel kalır: arada Shutdown gelirse onu kapatmaz.
        var window = new System.Windows.Window { ShowInTaskbar = false, Width = 1, Height = 1 };
        CoreWebView2Controller? ctl = null;
        bool restart = false;
        try
        {
            var hwnd = new WindowInteropHelper(window).EnsureHandle();
            var env = await WebEnv.GetAsync();
            ctl = await env.CreateCoreWebView2ControllerAsync(hwnd);

            if (gen != _gen)
            {
                // Bu arada kapatıldı (belki yeniden açıldı): bu başlatmayı at, gerekiyorsa baştan kur.
                ctl.Close();
                window.Close();
                restart = true;
                return;
            }

            _hostWindow = window;
            _ctl = ctl;
            // Chromium gizli sayfada medyayı yüklemeyi erteler (daha önce hiç çalmadıysa), o yüzden
            // denetleyici "görünür" kalır; barındıran pencere hiç gösterilmediği için ekranda bir şey yoktur.
            ctl.Bounds = new System.Drawing.Rectangle(0, 0, 1, 1);
            ctl.IsVisible = true;
            var core = ctl.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            WebEnv.MapHost(core);
            core.WebMessageReceived += OnPageMessage;
            core.NavigationCompleted += (_, _) =>
            {
                _ready = true;
                Send(LoadMessage(play: !Held));
            };
            core.Navigate(WebEnv.Origin + "music/player.html");
        }
        catch (Exception ex)
        {
            Log.Write("Müzik başlatılamadı: " + ex.Message);
            try { ctl?.Close(); } catch { /* önemli değil */ }
            if (_hostWindow != window) window.Close();
            if (gen == _gen) Shutdown();
        }
        finally
        {
            _starting = false;
            if (restart && _cfg.MusicOn) Ensure();
        }
    }

    private void OnPageMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var r = doc.RootElement;
            switch (r.GetProperty("type").GetString())
            {
                case "ended":
                    Next();
                    break;
                case "playing":
                    Playing = r.GetProperty("value").GetBoolean();
                    Changed?.Invoke();
                    break;
                case "error":
                    Log.Write("Müzik çalınamadı: " + Tracks[Index].File);
                    break;
            }
        }
        catch { /* bilinmeyen mesaj */ }
    }
}
