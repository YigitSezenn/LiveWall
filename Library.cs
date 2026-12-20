using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace LiveWall;

internal enum WallpaperKind { Video, Image, Web, Scene }

internal sealed class LibraryItem : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;
    private bool _isActive;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Path { get; set; } = "";
    public WallpaperKind Kind { get; set; }

    // Duvar kağıdına özel ayarlar (Wallpaper Engine'deki "özellikler").
    public StretchMode Stretch { get; set; } = StretchMode.Fill;
    public int Volume { get; set; } = 50;
    public double Speed { get; set; } = 1.0;
    public DateTime Added { get; set; } = DateTime.Now;

    /// <summary>Hazır sahne duvar kağıdının kimliği (Kind == Scene).</summary>
    public string? SceneId { get; set; }

    /// <summary>Sahneye özel özellikler (renk, hız, yoğunluk...).</summary>
    public Dictionary<string, JsonElement> Props { get; set; } = new();

    /// <summary>Yazar ve lisans (eski sürümlerde çevrimiçi eklenenler; CC lisansları atıf ister).</summary>
    public string? Credit { get; set; }
    /// <summary>Kaynak sayfası (eski sürümlerde çevrimiçi eklenen öğeler için).</summary>
    public string? SourceUrl { get; set; }

    [JsonIgnore]
    public bool IsUrl => Kind == WallpaperKind.Web &&
        (Path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
         Path.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    [JsonIgnore]
    public string KindLabel => Kind switch
    {
        WallpaperKind.Video => "VİDEO",
        WallpaperKind.Image => "RESİM",
        WallpaperKind.Scene => "SAHNE",
        _ => "WEB"
    };

    [JsonIgnore]
    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set { _thumbnail = value; Raise(nameof(Thumbnail)); }
    }

    [JsonIgnore]
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            Raise(nameof(IsActive));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class Playlist : INotifyPropertyChanged
{
    private string _name = "Yeni liste";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name
    {
        get => _name;
        set { _name = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name))); }
    }

    public List<string> ItemIds { get; set; } = new();
    public int IntervalMinutes { get; set; } = 10;
    public bool Shuffle { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed class LibraryData
{
    public List<LibraryItem> Items { get; set; } = new();
    public List<Playlist> Playlists { get; set; } = new();
}

/// <summary>Duvar kağıdı kütüphanesi: sadece dosya yollarını/adreslerini tutar, dosyaları kopyalamaz.</summary>
internal static class Library
{
    private static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".mov", ".mkv", ".webm" };   // .wmv/.avi: oynatıcı (Chromium) çözemez

    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".bmp" };

    private static readonly HashSet<string> WebExt = new(StringComparer.OrdinalIgnoreCase)
        { ".html", ".htm" };

    public static List<LibraryItem> Items { get; private set; } = new();
    public static List<Playlist> Playlists { get; private set; } = new();

    private static string FilePath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiveWall", "library.json");

    public static bool TryGetKind(string path, out WallpaperKind kind)
    {
        string ext = System.IO.Path.GetExtension(path);
        if (VideoExt.Contains(ext)) { kind = WallpaperKind.Video; return true; }
        if (ImageExt.Contains(ext)) { kind = WallpaperKind.Image; return true; }
        if (WebExt.Contains(ext)) { kind = WallpaperKind.Web; return true; }
        kind = default;
        return false;
    }

    public static void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            string text = File.ReadAllText(FilePath);
            using var doc = JsonDocument.Parse(text);

            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                // v0.2 biçimi: sadece öğe listesi.
                Items = JsonSerializer.Deserialize<List<LibraryItem>>(text) ?? new();
            }
            else
            {
                var data = JsonSerializer.Deserialize<LibraryData>(text);
                Items = data?.Items ?? new();
                Playlists = data?.Playlists ?? new();
            }
        }
        catch (Exception ex)
        {
            SafeFile.Quarantine(FilePath, ex);
            Items = new();
            Playlists = new();
        }
    }

    public static void Save()
    {
        try
        {
            var data = new LibraryData { Items = Items, Playlists = Playlists };
            SafeFile.WriteAtomic(FilePath,
                JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Write("Kütüphane kaydedilemedi: " + ex.Message); }
    }

    public static LibraryItem? Find(string? id) =>
        id == null ? null : Items.FirstOrDefault(i => i.Id == id);

    public static Playlist? FindPlaylist(string? id) =>
        id == null ? null : Playlists.FirstOrDefault(p => p.Id == id);

    /// <summary>Dosyayı ekler; zaten varsa mevcut kaydı döndürür. Desteklenmeyen türde null.</summary>
    public static LibraryItem? Add(string path)
    {
        if (!TryGetKind(path, out var kind) || !File.Exists(path)) return null;

        var existing = Items.FirstOrDefault(i =>
            string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing != null) return existing;

        var item = new LibraryItem
        {
            Title = System.IO.Path.GetFileNameWithoutExtension(path),
            Path = path,
            Kind = kind
        };
        Items.Add(item);
        Save();
        return item;
    }

    public static LibraryItem? AddUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;

        var existing = Items.FirstOrDefault(i =>
            string.Equals(i.Path, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase));
        if (existing != null) return existing;

        var item = new LibraryItem
        {
            Title = uri.Host,
            Path = uri.AbsoluteUri,
            Kind = WallpaperKind.Web
        };
        Items.Add(item);
        Save();
        return item;
    }

    /// <summary>Hazır sahneyi kütüphaneye ekler; zaten ekliyse mevcut kaydı döndürür.</summary>
    public static LibraryItem? AddScene(string sceneId)
    {
        var scene = SceneCatalog.Find(sceneId);
        if (scene == null) return null;

        var existing = Items.FirstOrDefault(i => i.Kind == WallpaperKind.Scene && i.SceneId == sceneId);
        if (existing != null) return existing;

        var item = new LibraryItem
        {
            Title = scene.Title,
            Path = sceneId,
            Kind = WallpaperKind.Scene,
            SceneId = sceneId,
            Props = scene.DefaultProps()
        };
        Items.Add(item);
        Save();
        return item;
    }

    public static void Remove(LibraryItem item)
    {
        Items.Remove(item);
        foreach (var p in Playlists) p.ItemIds.RemoveAll(id => id == item.Id);
        Save();
    }
}
