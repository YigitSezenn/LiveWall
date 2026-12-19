using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace LiveWall;

internal enum StretchMode { Fill, Fit, Stretch }

/// <summary>Başka bir uygulama durumunda duvar kağıdı ne yapsın (Wallpaper Engine'deki gibi).</summary>
internal enum PerfAction { Keep, Pause, Stop }

internal sealed class Settings
{
    /// <summary>Eski sürümden kalan alan; sadece taşıma için okunur.</summary>
    public string? CurrentId { get; set; }

    /// <summary>Monitör adı → "i:&lt;öğe id&gt;" (tek duvar kağıdı) ya da "p:&lt;liste id&gt;" (oynatma listesi).</summary>
    public Dictionary<string, string> Assignments { get; set; } = new();

    public bool Muted { get; set; } = true;
    public double Volume { get; set; } = 0.5;

    public PerfAction OnFullscreen { get; set; } = PerfAction.Pause;
    public PerfAction OnMaximized { get; set; } = PerfAction.Keep;
    public PerfAction OnFocused { get; set; } = PerfAction.Keep;
    public PerfAction OnBattery { get; set; } = PerfAction.Keep;

    /// <summary>Web ve sahne duvar kağıtları masaüstündeki fareyi takip etsin.</summary>
    public bool MouseInteraction { get; set; } = true;

    /// <summary>Sahne duvar kağıtları için kare hızı sınırı (Wallpaper Engine'deki FPS ayarı).</summary>
    public int FpsLimit { get; set; } = 60;

    /// <summary>Arayüzdeki 3D arka planı ve geçiş animasyonlarını azalt.</summary>
    public bool ReducedMotion { get; set; }

    // Arka plan müziği (uygulamayla gelen klasik kayıtlar)
    public bool MusicOn { get; set; }
    public double MusicVolume { get; set; } = 0.35;
    public int MusicTrack { get; set; }
    public bool MusicShuffle { get; set; }
    /// <summary>Tam ekran bir uygulama (oyun, film) açılınca müzik dursun.</summary>
    public bool MusicPauseFullscreen { get; set; } = true;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiveWall", "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (Exception ex) { SafeFile.Quarantine(FilePath, ex); }   // bozuk dosya: kenara al, varsayılanlarla devam
        return new Settings();
    }

    public void Save()
    {
        try
        {
            SafeFile.WriteAtomic(FilePath,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Write("Ayarlar kaydedilemedi: " + ex.Message); }
    }
}
