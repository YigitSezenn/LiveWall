using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace LiveWall;

/// <summary>
/// Tüm WebView2'ler (arayüz ve web/sahne duvar kağıtları) tek bir ortamı paylaşır:
/// tek tarayıcı süreci, daha az RAM. Uygulama dosyaları https://app.livewall/ altından sunulur.
/// </summary>
internal static class WebEnv
{
    public const string Host = "app.livewall";
    public const string Origin = "https://" + Host + "/";

    private static Task<CoreWebView2Environment>? _env;

    public static string WebRoot => Path.Combine(AppContext.BaseDirectory, "web");

    private static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiveWall", "webview");

    public static async Task<CoreWebView2Environment> GetAsync()
    {
        _env ??= CoreWebView2Environment.CreateAsync(null, DataDir,
            new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
        try
        {
            return await _env;
        }
        catch
        {
            _env = null; // bir sonraki denemede yeniden kur
            throw;
        }
    }

    public static void MapHost(CoreWebView2 core) =>
        core.SetVirtualHostNameToFolderMapping(Host, WebRoot, CoreWebView2HostResourceAccessKind.Allow);

    /// <summary>Video/resim oynatıcı sayfası; dosyanın klasörü bu adla eşlenir.</summary>
    public const string FileHost = "file.livewall";
    public static string PlayerUrl => Origin + "player/index.html";

    public static string SceneUrl(string sceneId) => Origin + "scenes/" + Uri.EscapeDataString(sceneId) + "/index.html";
}
