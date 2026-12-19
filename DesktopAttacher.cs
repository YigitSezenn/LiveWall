using System;
using System.Drawing;
using System.Text;

namespace LiveWall;

/// <summary>Masaüstü katman yapısı: pencereyi nereye bağlayacağımızı tarif eder.</summary>
internal sealed class DesktopHost
{
    public IntPtr Progman;
    public IntPtr Parent;
    public IntPtr DefView;   // SHELLDLL_DefView (ikonlar)
    public bool Raised;      // true: Windows 11 24H2+ yapısı (ikonlar Progman içinde)
}

/// <summary>
/// Pencereyi masaüstü ikonlarının arkasına yerleştirir.
///
/// Klasik yapı (Win 10, Win 11 ≤ 23H2): ikonlar üst seviye bir WorkerW içinde, duvar kağıdı
/// ondan sonraki kardeş WorkerW'de. Pencere o WorkerW'ye çocuk yapılır.
///
/// 24H2+ yapısı ("raised desktop"): ikonlar (SHELLDLL_DefView) Progman'ın çocuğu, duvar kağıdı
/// da Progman altında bir WorkerW. Sıradan bir çocuk pencere DWM tarafından hiç çizilmez; pencere
/// "layered" (alpha 255) olmalı, Progman'a bağlanmalı ve z-sırasında ikon katmanının hemen
/// arkasına konmalı.
/// </summary>
internal static class DesktopAttacher
{
    public static DesktopHost? Resolve()
    {
        IntPtr progman = Native.FindWindow("Progman", null);
        if (progman == IntPtr.Zero)
        {
            Log.Write("Progman bulunamadı.");
            return null;
        }

        // Explorer'dan WorkerW katmanını oluşturmasını iste (iki bilinen varyant).
        Native.SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1),
            Native.SMTO_NORMAL, 1000, out _);
        Native.SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero,
            Native.SMTO_NORMAL, 1000, out _);

        // Klasik yapı: SHELLDLL_DefView'u barındıran ÜST SEVİYE WorkerW'nin ardındaki WorkerW.
        IntPtr classicDefView = IntPtr.Zero;
        IntPtr classicWorker = IntPtr.Zero;
        Native.EnumWindows((top, _) =>
        {
            if (top == progman) return true;
            if (Native.GetClass(top) != "WorkerW") return true;
            IntPtr dv = Native.FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (dv != IntPtr.Zero)
            {
                classicDefView = dv;
                classicWorker = Native.FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
            }
            return true;
        }, IntPtr.Zero);

        DesktopHost host;
        if (classicWorker != IntPtr.Zero)
        {
            host = new DesktopHost
            {
                Progman = progman,
                Parent = classicWorker,
                DefView = classicDefView,
                Raised = false
            };
        }
        else
        {
            host = new DesktopHost
            {
                Progman = progman,
                Parent = progman,
                DefView = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null),
                Raised = true
            };
        }

        Log.Write($"Masaüstü yapısı: {(host.Raised ? "24H2+ (Progman)" : "klasik (WorkerW)")} | " +
                  $"OS {Environment.OSVersion.Version} | progman={Hex(progman)} parent={Hex(host.Parent)} defView={Hex(host.DefView)}");
        DumpChildren(progman);
        return host;
    }

    public static bool Attach(IntPtr hwnd, Rectangle bounds, out DesktopHost? hostOut)
    {
        hostOut = Resolve();
        var host = hostOut;
        if (host == null) return false;

        long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        ex |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        if (host.Raised) ex |= Native.WS_EX_LAYERED;
        Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));

        // 24H2: alpha, SetParent'tan ÖNCE verilmeli.
        if (host.Raised) Native.SetLayeredWindowAttributes(hwnd, 0, 255, Native.LWA_ALPHA);

        Native.SetParent(hwnd, host.Parent);

        long style = Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE).ToInt64();
        style = (style & ~Native.WS_POPUP) | Native.WS_CHILD | Native.WS_VISIBLE;
        Native.SetWindowLongPtr(hwnd, Native.GWL_STYLE, new IntPtr(style));

        Place(hwnd, host, bounds);

        bool visible = Native.IsWindowVisible(hwnd);
        bool parentOk = Native.GetParent(hwnd) == host.Parent;
        Native.GetWindowRect(hwnd, out var r);
        Log.Write($"Bağlandı hwnd={Hex(hwnd)} görünür={visible} ebeveynTamam={parentOk} " +
                  $"rect=({r.Left},{r.Top},{r.Right},{r.Bottom}) hedef={bounds}");
        return visible && parentOk;
    }

    /// <summary>Konum/boyut ve z-sırasını (24H2'de ikon katmanının hemen arkası) uygular.</summary>
    public static void Place(IntPtr hwnd, DesktopHost host, Rectangle bounds)
    {
        var pt = new Native.POINT { X = bounds.X, Y = bounds.Y };
        Native.ScreenToClient(host.Parent, ref pt);

        uint flags = Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED | Native.SWP_SHOWWINDOW;
        IntPtr insertAfter = IntPtr.Zero;
        if (host.Raised && host.DefView != IntPtr.Zero)
            insertAfter = host.DefView;          // ikonların hemen arkası
        else
            flags |= Native.SWP_NOZORDER;

        Native.SetWindowPos(hwnd, insertAfter, pt.X, pt.Y, bounds.Width, bounds.Height, flags);
    }

    /// <summary>Explorer yeniden başlamış ya da katmanlar değişmiş mi?</summary>
    public static bool IsHealthy(IntPtr hwnd, DesktopHost host)
    {
        if (!Native.IsWindow(hwnd) || !Native.IsWindow(host.Parent)) return false;
        if (Native.GetParent(hwnd) != host.Parent) return false;
        if (Native.FindWindow("Progman", null) != host.Progman) return false;
        if (host.DefView != IntPtr.Zero && !Native.IsWindow(host.DefView)) return false;
        return true;
    }

    /// <summary>24H2'de z-sırası kayarsa (ikonların önüne/arkasına geçerse) yeniden oturtur.</summary>
    public static void ReassertZOrder(IntPtr hwnd, DesktopHost host)
    {
        if (!host.Raised || host.DefView == IntPtr.Zero) return;
        Native.SetWindowPos(hwnd, host.DefView, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    /// <summary>Çıkışta Windows'un gerçek duvar kağıdını yeniden çizmesini sağlar.</summary>
    public static void RefreshDesktop() =>
        Native.SystemParametersInfo(Native.SPI_SETDESKWALLPAPER, 0, null, 0);

    private static string Hex(IntPtr p) => "0x" + p.ToInt64().ToString("X");

    private static void DumpChildren(IntPtr progman)
    {
        try
        {
            var sb = new StringBuilder("Progman altındakiler: ");
            Native.EnumChildWindows(progman, (h, _) =>
            {
                Native.GetWindowRect(h, out var r);
                sb.Append($"[{Native.GetClass(h)} {Hex(h)} görünür={Native.IsWindowVisible(h)} " +
                          $"({r.Left},{r.Top},{r.Right},{r.Bottom})] ");
                return true;
            }, IntPtr.Zero);
            Log.Write(sb.ToString());
        }
        catch { /* sadece tanılama */ }
    }
}
