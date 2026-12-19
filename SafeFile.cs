using System;
using System.IO;

namespace LiveWall;

/// <summary>Kullanıcı verisi (kütüphane, ayarlar) için güvenli dosya işlemleri.</summary>
internal static class SafeFile
{
    /// <summary>
    /// Önce geçici dosyaya yazar, sonra yerine koyar: yazma yarıda kalırsa (çökme, elektrik)
    /// eski dosya sağlam kalır.
    /// </summary>
    public static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        if (File.Exists(path)) File.Replace(tmp, path, null);
        else File.Move(tmp, path);
    }

    /// <summary>
    /// Okunamayan dosyayı kenara alır (.bad-tarih). Sonraki kayıt boş veriyle onun üstüne yazıp
    /// kullanıcının kütüphanesini silmesin; dosya elle kurtarılabilsin.
    /// </summary>
    public static void Quarantine(string path, Exception ex)
    {
        try
        {
            string bad = path + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.Move(path, bad);
            Log.Write($"{Path.GetFileName(path)} okunamadı ({ex.Message}); {Path.GetFileName(bad)} olarak saklandı.");
        }
        catch (Exception e2)
        {
            Log.Write($"{Path.GetFileName(path)} okunamadı ve kenara alınamadı: {e2.Message}");
        }
    }
}
