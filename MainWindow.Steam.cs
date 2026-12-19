using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LiveWall;

/// <summary>
/// Atölye sekmesi: Steam'in kendi Wallpaper Engine Atölyesi sayfası, arayüzün üstüne yerleştirilen ikinci bir
/// WebView2'de açılır. API anahtarı gerekmez; kullanıcı Steam'e bu sayfada giriş yapar (oturum WebView2
/// profilinde kalır) ve "Abone ol"a doğrudan basar. Dosyayı Steam istemcisi indirir, SteamWorkshop klasörü izleyip
/// öğeyi kütüphaneye ekler. Sayfa sadece Steam alan adlarında gezinir; dış bağlantılar varsayılan tarayıcıda açılır.
/// </summary>
public partial class MainWindow
{
    private const string SteamHome =
        "https://steamcommunity.com/workshop/browse/?appid=431960&requiredtags%5B%5D=Everyone" +
        "&requiredtags%5B%5D=Video&browsesort=trend&section=readytouseitems&actualsort=trend&days=7";

    private WebView2? _steam;
    private bool _steamStarting, _steamWanted;
    private Rect _steamRect;

    private static bool IsSteamHost(Uri u)
    {
        if (u.Scheme != Uri.UriSchemeHttps) return false;
        string h = u.Host.ToLowerInvariant();
        return h == "steamcommunity.com" || h.EndsWith(".steamcommunity.com") ||
               h == "steampowered.com" || h.EndsWith(".steampowered.com");
    }

    private void OnSteamView(JsonElement m)
    {
        _steamWanted = Bool(m, "show") ?? false;
        if (_steamWanted)
        {
            double x = Num(m, "x") ?? 0, y = Num(m, "y") ?? 0, w = Num(m, "w") ?? 0, h = Num(m, "h") ?? 0;
            _steamRect = new Rect(Math.Max(0, x), Math.Max(0, y), Math.Max(0, w), Math.Max(0, h));
            if (_steam == null) { StartSteamView(); return; }
        }
        ApplySteamView();
    }

    private void ApplySteamView()
    {
        if (_steam == null) return;
        bool show = _steamWanted && _steamRect.Width > 20 && _steamRect.Height > 20;
        if (show)
        {
            _steam.Margin = new Thickness(_steamRect.X, _steamRect.Y, 0, 0);
            _steam.Width = _steamRect.Width;
            _steam.Height = _steamRect.Height;
        }
        _steam.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        // İki WebView2 de ayrı Win32 alt pencere: sonradan eklenen, arayüzün arkasında kalabiliyor. En üste al.
        if (show && _steam.Handle != IntPtr.Zero)
            SetWindowPos(_steam.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // NOSIZE|NOMOVE|NOACTIVATE
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    private async void StartSteamView()
    {
        if (_steamStarting) return;
        _steamStarting = true;
        var v = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 27, 40, 56),
        };
        Root.Children.Add(v);
        try
        {
            await v.EnsureCoreWebView2Async(await WebEnv.GetAsync());
        }
        catch (Exception ex)
        {
            Log.Write("Steam görünümü açılamadı: " + ex.Message);
            Root.Children.Remove(v);
            _steamStarting = false;
            Toast("Steam Atölyesi açılamadı.", "error");
            return;
        }
        _steamStarting = false;
        if (_closed) { v.Dispose(); return; }
        _steam = v;

        var core = v.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("LIVEWALL_DEVTOOLS") == "1";
        core.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) { e.Cancel = true; return; }
            if (IsSteamHost(u)) { PostSteamNav(true); return; }
            e.Cancel = true;
            OpenExternal(u);
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u))
            {
                if (IsSteamHost(u)) core.Navigate(u.AbsoluteUri);
                else OpenExternal(u);
            }
        };
        core.NavigationCompleted += (_, _) => PostSteamNav(false);
        core.HistoryChanged += (_, _) => PostSteamNav(false);
        core.Navigate(SteamHome);
        ApplySteamView();
    }

    /// <summary>Steam dışı bağlantılar: http(s) varsayılan tarayıcıda, steam:// Steam istemcisinde açılır.</summary>
    private static void OpenExternal(Uri u)
    {
        if (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp || u.Scheme == "steam")
            OpenUrl(u.AbsoluteUri);
    }

    private void PostSteamNav(bool loading)
    {
        var core = _steam?.CoreWebView2;
        if (core == null) return;
        Post(new JsonObject
        {
            ["type"] = "steamNav",
            ["loading"] = loading,
            ["canBack"] = core.CanGoBack,
            ["canForward"] = core.CanGoForward,
            ["title"] = core.DocumentTitle,
        });
    }

    private void OnSteamNav(string? action)
    {
        var core = _steam?.CoreWebView2;
        if (core == null) return;
        switch (action)
        {
            case "back": if (core.CanGoBack) core.GoBack(); break;
            case "forward": if (core.CanGoForward) core.GoForward(); break;
            case "reload": core.Reload(); break;
            case "home": core.Navigate(SteamHome); break;
            case "external":
                if (Uri.TryCreate(core.Source, UriKind.Absolute, out var u) && IsSteamHost(u)) OpenUrl(u.AbsoluteUri);
                break;
        }
    }

    private void DisposeSteamView()
    {
        try { _steam?.Dispose(); } catch { /* önemli değil */ }
        _steam = null;
    }
}
