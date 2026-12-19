using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LiveWall;

/// <summary>
/// Wallpaper Engine'in Steam Atölyesi ile entegrasyon. Dosya indirmez: kullanıcı öğeye Steam'de abone olur,
/// dosyayı Steam indirir (steamapps\workshop\content\431960\&lt;id&gt;), LiveWall o klasörü tarayıp video ve web
/// türündeki öğeleri kütüphaneye ekler. "scene" türü Wallpaper Engine'e özel paket biçimi olduğu için desteklenmez.
/// Göz atma, Atölye sekmesinde gömülü Steam sayfasıyla yapılır (MainWindow.Steam.cs).
/// </summary>
internal static class SteamWorkshop
{
    public const int AppId = 431960;
    private static readonly List<FileSystemWatcher> Watchers = new();
    private static System.Windows.Threading.DispatcherTimer? _debounce;

    /// <summary>Yeni abonelik indirilip içe aktarıldığında (eklenen sayı).</summary>
    public static event Action<int>? Imported;

    public static bool IsValidId(string? id) => id != null && Regex.IsMatch(id, "^[0-9]{1,20}$");

    public static string PageUrl(string id) => "https://steamcommunity.com/sharedfiles/filedetails/?id=" + id;

    // ---------- Yerel klasörler ----------

    public static List<string> ContentFolders()
    {
        var list = new List<string>();
        try
        {
            var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (string.IsNullOrEmpty(steam)) return list;
            var libs = new List<string> { steam };
            var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            foreach (var lib in libs.Select(l => Path.GetFullPath(l)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var c = Path.Combine(lib, "steamapps", "workshop", "content", AppId.ToString());
                if (Directory.Exists(c)) list.Add(c);
            }
        }
        catch (Exception ex) { Log.Write("Steam klasörleri okunamadı: " + ex.Message); }
        return list;
    }

    public static bool IsWallpaperEngineInstalled()
    {
        try
        {
            var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (string.IsNullOrEmpty(steam)) return false;
            if (Directory.Exists(Path.Combine(steam, "steamapps", "common", "wallpaper_engine"))) return true;
            return ContentFolders().Count > 0;
        }
        catch { return false; }
    }

    public sealed record LocalItem(string Id, string Title, string Type, string? File);

    /// <summary>Steam'in indirdiği Atölye öğeleri (project.json'dan).</summary>
    public static List<LocalItem> ScanLocal()
    {
        var items = new List<LocalItem>();
        foreach (var root in ContentFolders())
        {
            foreach (var dir in SafeDirs(root))
            {
                var id = Path.GetFileName(dir);
                if (!IsValidId(id)) continue;
                var pj = Path.Combine(dir, "project.json");
                if (!File.Exists(pj)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(pj),
                        new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                    var r = doc.RootElement;
                    string title = r.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : id;
                    string type = r.TryGetProperty("type", out var ty) && ty.ValueKind == JsonValueKind.String ? ty.GetString()!.ToLowerInvariant() : "";
                    string? file = r.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
                    string? full = null;
                    if (file != null)
                    {
                        full = Path.GetFullPath(Path.Combine(dir, file));
                        // project.json klasör dışını göstermesin
                        if (!full.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                            full = null;
                    }
                    items.Add(new LocalItem(id, title, type, full));
                }
                catch (Exception ex) { Log.Write($"Atölye öğesi okunamadı ({id}): {ex.Message}"); }
            }
        }
        return items;
    }

    private static IEnumerable<string> SafeDirs(string root)
    {
        try { return Directory.GetDirectories(root); } catch { return Array.Empty<string>(); }
    }

    public static bool IsSupported(LocalItem it) =>
        it.File != null && (it.Type == "video" || it.Type == "web") && Library.TryGetKind(it.File, out _);

    /// <summary>Desteklenen yerel öğeleri kütüphaneye ekler (zaten ekliyse atlar). ids null ise hepsi.</summary>
    public static (int added, int unsupported) Import(IReadOnlyCollection<string>? ids = null)
    {
        int added = 0, unsupported = 0;
        foreach (var it in ScanLocal())
        {
            if (ids != null && !ids.Contains(it.Id)) continue;
            if (!IsSupported(it)) { unsupported++; continue; }
            if (Library.Items.Any(i => string.Equals(i.Path, it.File, StringComparison.OrdinalIgnoreCase))) continue;
            var item = Library.Add(it.File!);
            if (item == null) { unsupported++; continue; }
            item.Title = it.Title;
            item.Credit = "Steam Atölyesi";
            item.SourceUrl = PageUrl(it.Id);
            added++;
        }
        if (added > 0) { Library.Save(); Log.Write($"Steam Atölyesi: {added} öğe içe aktarıldı."); }
        return (added, unsupported);
    }

    /// <summary>Kütüphanedeki öğe hangi Atölye id'sinden geldi (yoksa null).</summary>
    public static string? IdOf(LibraryItem it)
    {
        if (it.SourceUrl == null || !it.SourceUrl.StartsWith("https://steamcommunity.com/sharedfiles/filedetails/?id=")) return null;
        var id = it.SourceUrl[(it.SourceUrl.IndexOf("?id=") + 4)..];
        return IsValidId(id) ? id : null;
    }

    // ---------- Yeni abonelikleri izleme ----------

    /// <summary>
    /// Steam yeni abone olunan öğeyi indirince project.json belirir; birkaç saniye bekleyip (dosyalar tamamlansın)
    /// sadece yeni öğeleri içe aktarır. Daha önce var olan abonelikler otomatik eklenmez, onlar için "içe aktar" var.
    /// </summary>
    public static void StartWatching()
    {
        if (Watchers.Count > 0) return;
        var known = new HashSet<string>(ScanLocal().Select(i => i.Id));
        var pending = new HashSet<string>();
        _debounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            var ids = pending.Where(id => !known.Contains(id)).ToList();
            pending.Clear();
            if (ids.Count == 0) return;
            var (added, _) = Import(ids);
            foreach (var id in ids)
                if (ScanLocal().Any(i => i.Id == id)) known.Add(id);
            if (added > 0) Imported?.Invoke(added);
        };
        foreach (var root in ContentFolders())
        {
            try
            {
                var w = new FileSystemWatcher(root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
                FileSystemEventHandler h = (_, e) =>
                {
                    var rel = Path.GetRelativePath(root, e.FullPath);
                    var id = rel.Split(Path.DirectorySeparatorChar)[0];
                    if (!IsValidId(id)) return;
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        pending.Add(id);
                        _debounce!.Stop();
                        _debounce.Start();
                    });
                };
                w.Created += h;
                w.Changed += h;
                w.Renamed += (s, e) => h(s, e);
                w.EnableRaisingEvents = true;
                Watchers.Add(w);
            }
            catch (Exception ex) { Log.Write("Atölye klasörü izlenemiyor: " + ex.Message); }
        }
    }
}
