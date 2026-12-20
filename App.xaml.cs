using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace LiveWall;

public partial class App : System.Windows.Application
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "LiveWall";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private readonly List<WallpaperWindow> _windows = new();
    private readonly Dictionary<string, Runner> _runners = new();
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _pauseItem;
    private DispatcherTimer? _timer;
    private MainWindow? _main;
    private bool _userPaused;
    private int _tick;
    private DateTime _lastAdvanceCheck = DateTime.Now;

    internal Settings Config { get; private set; } = new();
    internal MusicPlayer Music { get; private set; } = null!;
    private Forms.ToolStripMenuItem? _musicItem;
    private Forms.ToolStripMenuItem? _musicPauseItem;
    internal bool UserPaused => _userPaused;
    internal event Action? StatusChanged;
    /// <summary>Bir duvar kağıdı açılamadı (arayüz açıksa bildirim gösterir).</summary>
    internal event Action<string>? WallpaperFailed;

    // ---------- Oynatma listesi ilerletici ----------

    private sealed class Runner
    {
        private static readonly Random Rng = new();
        private List<string> _order = new();
        private int _index;

        public Playlist Source { get; }
        public DateTime Next { get; private set; }
        private DateTime _started;

        public Runner(Playlist source)
        {
            Source = source;
            Rebuild(null);
            ResetTimer();
        }

        public string? Current => _order.Count == 0 ? null : _order[_index % _order.Count];

        public void Advance()
        {
            if (_order.Count == 0) Rebuild(null);
            else
            {
                _index++;
                if (_index >= _order.Count) Rebuild(_order[^1]);
            }
            ResetTimer();
        }

        /// <summary>
        /// Liste düzenlendi (öğe eklendi/çıkarıldı, karışık değişti): sıra yeniden kurulur ama
        /// ekrandaki duvar kağıdı (hâlâ listedeyse) yerinde kalır ve sayaç sıfırlanmaz.
        /// </summary>
        public void Sync()
        {
            string? cur = Current;
            Rebuild(null);
            int i = cur == null ? -1 : _order.IndexOf(cur);
            if (i > 0) { _order.RemoveAt(i); _order.Insert(0, cur!); }
        }

        /// <summary>Süre değişti: yeni süre şu anki duvar kağıdının başladığı andan sayılır.</summary>
        public void Reschedule() =>
            Next = _started.AddMinutes(Math.Max(1, Source.IntervalMinutes));

        /// <summary>Duvar kağıdı duraklatılmışken sayaç ilerlemesin.</summary>
        public void Hold(TimeSpan by)
        {
            Next += by;
            _started += by;
        }

        private void Rebuild(string? previousLast)
        {
            _order = Source.ItemIds.Where(id => Library.Find(id) != null).ToList();
            if (Source.Shuffle)
            {
                _order = _order.OrderBy(_ => Rng.Next()).ToList();
                // Tur değişiminde aynı duvar kağıdı art arda gelmesin
                if (_order.Count > 1 && _order[0] == previousLast)
                    (_order[0], _order[^1]) = (_order[^1], _order[0]);
            }
            _index = 0;
        }

        private void ResetTimer()
        {
            _started = DateTime.Now;
            Next = _started.AddMinutes(Math.Max(1, Source.IntervalMinutes));
        }
    }

    // ---------- Açılış ----------

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, "LiveWall.SingleInstance", out bool isNew);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "LiveWall.Show");

        if (!isNew)
        {
            // Zaten çalışıyor: var olan örneğe "pencereyi aç" de ve çık.
            _showEvent.Set();
            Shutdown();
            return;
        }

        ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => Dispatcher.BeginInvoke(ShowMain), null, Timeout.Infinite, false);

        Log.Write("---- LiveWall başladı ----");

        Config = Settings.Load();
        Music = new MusicPlayer(Config);
        Music.Changed += () => { UpdateMusicMenu(); StatusChanged?.Invoke(); };
        Library.Load();
        MigrateLegacy();

        BuildTray();
        Music.Init();
        CreateWindows();

        // 2 saniyede bir ucuz kontrol: CPU'yu fark edilir seviyede yemez.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();

        // Monitör takılıp çıkarılırsa pencereleri yeniden kur.
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            Log.Write("Ekran ayarları değişti, pencereler yeniden kuruluyor.");
            CreateWindows();
        });

        // Windows ile başlayınca ("--tray") pencere açma, sadece duvar kağıdını göster.
        bool silent = e.Args.Contains("--tray");
        if (!silent || Library.Items.Count == 0) ShowMain();
    }

    private void MigrateLegacy()
    {
        // v0.2: tek "CurrentId" vardı. Tüm monitörlere atama olarak taşı.
        if (Config.CurrentId != null && Config.Assignments.Count == 0 && Library.Find(Config.CurrentId) != null)
        {
            foreach (var s in Forms.Screen.AllScreens)
                Config.Assignments[s.DeviceName] = "i:" + Config.CurrentId;
        }
        if (Config.CurrentId != null)
        {
            Config.CurrentId = null;
            Config.Save();
        }
    }

    // ---------- Pencereler ----------

    private void CreateWindows()
    {
        foreach (var w in _windows) w.Close();
        _windows.Clear();

        foreach (var screen in Forms.Screen.AllScreens)
            _windows.Add(MakeWindow(screen));

        ApplyAssignments();
        CheckPerformance();
        RefreshActiveFlags();
    }

    private WallpaperWindow MakeWindow(Forms.Screen screen)
    {
        var w = new WallpaperWindow(screen);
        w.Failed += msg =>
        {
            Log.Write("HATA: " + msg);
            if (WallpaperFailed != null) WallpaperFailed(msg);   // arayüz açık: orada göster
            else _tray?.ShowBalloonTip(5000, "LiveWall", msg, Forms.ToolTipIcon.Error);
        };
        w.Show();
        return w;
    }

    internal void ShowMain()
    {
        if (_main == null)
        {
            _main = new MainWindow();
            _main.Closed += (_, _) =>
            {
                _main = null;
                GC.Collect(); // arayüz kapanınca belleği hemen geri ver
            };
            _main.Show();
        }
        else
        {
            if (_main.WindowState == System.Windows.WindowState.Minimized)
                _main.WindowState = System.Windows.WindowState.Normal;
            _main.Activate();
        }
    }

    internal List<(string Device, string Label)> GetScreens()
    {
        var list = new List<(string Device, string Label)>();
        int i = 1;
        foreach (var s in Forms.Screen.AllScreens)
        {
            list.Add((s.DeviceName, "Monitör " + i + (s.Primary ? " (Ana)" : "")));
            i++;
        }
        return list;
    }

    // ---------- Atamalar (monitör → duvar kağıdı / liste) ----------

    private string? GetAssignment(string device)
    {
        if (Config.Assignments.TryGetValue(device, out var v)) return v;
        // Ataması olmayan monitör, mevcut atamalardan birini alır.
        return Config.Assignments.Values.FirstOrDefault();
    }

    private LibraryItem? ResolveItem(string device)
    {
        string? val = GetAssignment(device);
        if (val == null) return null;

        if (val.StartsWith("i:")) return Library.Find(val.Substring(2));

        if (val.StartsWith("p:"))
        {
            if (!_runners.TryGetValue(device, out var runner))
            {
                var pl = Library.FindPlaylist(val.Substring(2));
                if (pl == null || pl.ItemIds.Count == 0) return null;
                runner = new Runner(pl);
                _runners[device] = runner;
            }
            return Library.Find(runner.Current);
        }
        return null;
    }

    private void ApplyAssignments()
    {
        for (int i = 0; i < _windows.Count; i++)
        {
            var w = _windows[i];
            w.SetItem(ResolveItem(w.DeviceName), Config.Muted, Config.Volume);
        }
    }

    internal void Apply(string? device, string value)
    {
        var targets = device == null
            ? Forms.Screen.AllScreens.Select(s => s.DeviceName).ToList()
            : new List<string> { device };

        foreach (var t in targets)
        {
            Config.Assignments[t] = value;
            _runners.Remove(t);
        }
        Config.Save();

        _userPaused = false;
        ApplyAssignments();
        CheckPerformance();
        RefreshActiveFlags();
    }

    internal void RefreshItem(LibraryItem item)
    {
        foreach (var w in _windows)
            if (w.Item?.Id == item.Id)
                w.SetItem(item, Config.Muted, Config.Volume);
    }

    internal void OnItemRemoved(string id)
    {
        foreach (var key in Config.Assignments.Where(kv => kv.Value == "i:" + id).Select(kv => kv.Key).ToList())
            Config.Assignments.Remove(key);
        Config.Save();

        foreach (var r in _runners.Values) r.Sync();
        ApplyAssignments();
        RefreshActiveFlags();
    }

    internal void OnPlaylistItemsChanged()
    {
        foreach (var r in _runners.Values) r.Sync();
        ApplyAssignments();
        RefreshActiveFlags();
    }

    internal void OnPlaylistIntervalChanged()
    {
        foreach (var r in _runners.Values) r.Reschedule();
    }

    internal void OnPlaylistDeleted(string id)
    {
        foreach (var key in Config.Assignments.Where(kv => kv.Value == "p:" + id).Select(kv => kv.Key).ToList())
            Config.Assignments.Remove(key);
        Config.Save();

        _runners.Clear();
        ApplyAssignments();
        RefreshActiveFlags();
    }

    internal void NextWallpaper()
    {
        foreach (var r in _runners.Values) r.Advance();

        // Oynatma listesi olmayan ekranlar: kütüphanedeki bir sonraki (oynatılabilir) duvar kağıdına geç.
        var playable = Library.Items
            .Where(i => i.Kind == WallpaperKind.Scene || i.IsUrl || System.IO.File.Exists(i.Path))
            .ToList();
        bool changed = false;
        foreach (var s in Forms.Screen.AllScreens)
        {
            if (!Config.Assignments.TryGetValue(s.DeviceName, out var a) || !a.StartsWith("i:")) continue;
            if (playable.Count < 2) continue;
            int idx = playable.FindIndex(i => i.Id == a[2..]);
            Config.Assignments[s.DeviceName] = "i:" + playable[(idx + 1) % playable.Count].Id;
            changed = true;
        }
        if (changed) Config.Save();

        _userPaused = false;
        ApplyAssignments();
        CheckPerformance();
        RefreshActiveFlags();
    }

    internal void RefreshActiveFlags()
    {
        var ids = _windows.Select(w => w.Item?.Id).Where(x => x != null).ToHashSet();
        foreach (var it in Library.Items) it.IsActive = ids.Contains(it.Id);
    }

    /// <summary>Öğe kimliği → üzerinde oynadığı monitör numaraları (1'den başlar).</summary>
    internal Dictionary<string, List<int>> ActiveMap()
    {
        var map = new Dictionary<string, List<int>>();
        int i = 1;
        foreach (var s in Forms.Screen.AllScreens)
        {
            var id = _windows.FirstOrDefault(x => x.DeviceName == s.DeviceName)?.Item?.Id;
            if (id != null)
            {
                if (!map.TryGetValue(id, out var list)) map[id] = list = new List<int>();
                list.Add(i);
            }
            i++;
        }
        return map;
    }

    internal string DescribeActive(string itemId)
    {
        var names = new List<string>();
        int i = 1;
        foreach (var s in Forms.Screen.AllScreens)
        {
            var w = _windows.FirstOrDefault(x => x.DeviceName == s.DeviceName);
            if (w?.Item?.Id == itemId) names.Add("Monitör " + i);
            i++;
        }
        return names.Count == 0 ? "" : "Aktif: " + string.Join(", ", names);
    }

    internal void SettingsChanged()
    {
        Config.Save();
        ApplyAssignments();
        CheckPerformance();
    }

    // ---------- Zamanlayıcı: performans kuralları, liste ilerletme, sağlık ----------

    private void OnTick()
    {
        _tick++;
        CheckPerformance();
        AdvancePlaylists();

        // ~6 saniyede bir: Explorer yeniden başladıysa ya da katmanlar kaydıysa düzelt.
        if (_tick % 3 == 0 && _windows.Any(w => !w.CheckHealth()))
        {
            Log.Write("Masaüstü katmanı bozulmuş (Explorer yeniden başlamış olabilir), yeniden bağlanılıyor.");
            CreateWindows();
        }
    }

    private void AdvancePlaylists()
    {
        if (_runners.Count == 0) return;

        bool changed = false;
        var now = DateTime.Now;
        var held = now - _lastAdvanceCheck;
        _lastAdvanceCheck = now;
        foreach (var (device, r) in _runners)
        {
            // Bu monitördeki duvar kağıdı duraklatılmış/durdurulmuşsa liste de bekler
            var w = _windows.FirstOrDefault(x => x.DeviceName == device);
            if (_userPaused || (w != null && w.State != PlayState.Playing))
            {
                if (held > TimeSpan.Zero && held < TimeSpan.FromMinutes(1)) r.Hold(held);
                continue;
            }
            if (r.Next <= now)
            {
                r.Advance();
                changed = true;
            }
        }
        if (changed)
        {
            ApplyAssignments();
            RefreshActiveFlags();
        }
    }

    private static bool SameMonitor(Native.RECT m, Rectangle b) =>
        m.Left == b.Left && m.Top == b.Top && m.Right == b.Right && m.Bottom == b.Bottom;

    private static PerfAction Max(PerfAction a, PerfAction b) =>
        (PerfAction)Math.Max((int)a, (int)b);

    private void CheckPerformance()
    {
        if (_windows.Count == 0) return;

        var fg = FullscreenWatcher.Query();
        bool onBattery =
            Forms.SystemInformation.PowerStatus.PowerLineStatus == Forms.PowerLineStatus.Offline;

        foreach (var w in _windows)
        {
            var act = PerfAction.Keep;
            if (onBattery) act = Max(act, Config.OnBattery);

            if (fg is { } f && SameMonitor(f.Monitor, w.ScreenBounds))
            {
                act = Max(act, Config.OnFocused);
                if (f.Maximized) act = Max(act, Config.OnMaximized);
                if (f.Fullscreen) act = Max(act, Config.OnFullscreen);
            }

            var desired = act switch
            {
                PerfAction.Stop => PlayState.Stopped,
                PerfAction.Pause => PlayState.Paused,
                _ => PlayState.Playing
            };
            if (_userPaused && desired == PlayState.Playing) desired = PlayState.Paused;

            w.SetState(desired);
        }

        // Müzik: kullanıcı duraklattıysa ya da (ayar açıksa) tam ekran bir uygulama varsa sus.
        Music.SetSuspended(_userPaused || (Config.MusicPauseFullscreen && fg is { Fullscreen: true }));

        if (_pauseItem != null) _pauseItem.Text = _userPaused ? "Devam ettir" : "Duraklat";
        StatusChanged?.Invoke();
    }

    internal void TogglePause()
    {
        _userPaused = !_userPaused;
        CheckPerformance();
    }

    internal string StatusSummary()
    {
        if (_windows.Count == 0) return "";
        string s = _userPaused ? "Duraklatıldı"
            : _windows.Any(w => w.State == PlayState.Stopped) ? "Otomatik durduruldu"
            : _windows.Any(w => w.State == PlayState.Paused) ? "Otomatik duraklatıldı"
            : "Çalışıyor";
        return _windows.Count + " monitör  •  " + s;
    }

    // ---------- Tepsi ----------

    private void BuildTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("LiveWall'u aç", null, (_, _) => ShowMain());

        _pauseItem = new Forms.ToolStripMenuItem("Duraklat");
        _pauseItem.Click += (_, _) => TogglePause();
        menu.Items.Add(_pauseItem);

        menu.Items.Add("Sonraki duvar kağıdı", null, (_, _) => NextWallpaper());

        _musicItem = new Forms.ToolStripMenuItem("Müzik");
        _musicItem.Click += (_, _) => Music.Toggle();
        menu.Items.Add(_musicItem);
        _musicPauseItem = new Forms.ToolStripMenuItem("Müziği duraklat");
        _musicPauseItem.Click += (_, _) => Music.PlayPause();
        menu.Items.Add(_musicPauseItem);
        menu.Items.Add("Sonraki parça", null, (_, _) => Music.Next());
        UpdateMusicMenu();
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Çıkış", null, (_, _) => ExitApp());

        _tray = new Forms.NotifyIcon
        {
            Icon = TrayIcon(),
            Text = "LiveWall",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.DoubleClick += (_, _) => ShowMain();
    }

    /// <summary>
    /// Tepside LiveWall logosu: .ico içinden tepsi boyutuna (genelde 16, yüksek DPI'da 20-32 px) en uygun kare seçilir.
    /// Dosya okunamazsa Windows'un varsayılan simgesi.
    /// </summary>
    private static Icon TrayIcon()
    {
        try
        {
            var res = GetResourceStream(new Uri("pack://application:,,,/Assets/LiveWall.ico"));
            if (res != null)
                using (res.Stream)
                    return new Icon(res.Stream, Forms.SystemInformation.SmallIconSize);
        }
        catch (Exception ex) { Log.Write("Tepsi simgesi yüklenemedi: " + ex.Message); }
        return SystemIcons.Application;
    }

    private void UpdateMusicMenu()
    {
        if (_musicItem == null) return;
        _musicItem.Checked = Config.MusicOn;
        _musicItem.Text = Config.MusicOn ? "Müzik: " + MusicPlayer.Tracks[Music.Index].Title : "Müzik";
        if (_musicPauseItem != null)
        {
            _musicPauseItem.Visible = Config.MusicOn;
            _musicPauseItem.Text = Music.UserPaused ? "Müziği sürdür" : "Müziği duraklat";
        }
    }

    // ---------- Otomatik başlatma ----------

    internal static bool IsAutoStartEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(RunValueName) != null;
    }

    internal static void SetAutoStart(bool enable)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        if (key == null) return;
        if (enable)
            key.SetValue(RunValueName, $"\"{Environment.ProcessPath}\" --tray");
        else
            key.DeleteValue(RunValueName, throwOnMissingValue: false);
    }

    // ---------- Çıkış ----------

    /// <summary>
    /// İndirilmiş kurulum dosyasını sessiz çalıştırıp uygulamayı kapatır. Kurulum (UPDATE=1 ile) bitince yeni sürümü açar.
    /// Tek örnek kilidi önce bırakılır: kurulum onu "uygulama hâlâ açık" diye beklemesin.
    /// </summary>
    internal void InstallUpdateAndExit(string setupPath, string appDir)
    {
        Log.Write("Güncelleme kuruluyor: " + setupPath);
        try { _mutex?.ReleaseMutex(); } catch (ApplicationException) { }
        _mutex?.Dispose();
        _mutex = null;
        var psi = new System.Diagnostics.ProcessStartInfo(setupPath) { UseShellExecute = true };
        foreach (var a in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/UPDATE=1",
                                  "/DIR=" + appDir.TrimEnd('\\') })
            psi.ArgumentList.Add(a);
        System.Diagnostics.Process.Start(psi);
        ExitApp();
    }

    internal void ExitApp()
    {
        Log.Write("Çıkış.");
        _timer?.Stop();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        _main?.Close();
        Music.Shutdown();
        foreach (var w in _windows) w.Close();
        _windows.Clear();
        DesktopAttacher.RefreshDesktop();
        Shutdown();
    }
}
