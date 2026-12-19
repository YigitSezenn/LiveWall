using System;
using System.IO;

namespace LiveWall;

/// <summary>Basit günlük: %AppData%\LiveWall\log.txt. Sorun olursa bu dosya bakılır.</summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiveWall", "log.txt");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 512 * 1024) File.Delete(FilePath);
                File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss}  {message}{Environment.NewLine}");
            }
        }
        catch { /* günlük yazılamazsa uygulamayı etkilemesin */ }
    }
}
