using System;

namespace LiveWall;

/// <summary>Ön plandaki (başka bir uygulamaya ait) pencerenin durumu.</summary>
internal readonly struct ForegroundInfo
{
    public Native.RECT Monitor { get; init; }
    public bool Fullscreen { get; init; }
    public bool Maximized { get; init; }
}

internal static class FullscreenWatcher
{
    // Masaüstü/kabuk parçaları: bunlar "başka uygulama odakta" sayılmaz.
    private static readonly string[] ShellClasses =
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow",
        "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow", "ForegroundStaging"
    };

    private const long WS_CAPTION = 0x00C00000L;

    public static ForegroundInfo? Query()
    {
        IntPtr fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero) return null;

        Native.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return null;

        if (!Native.IsWindowVisible(fg) || Native.IsIconic(fg)) return null;
        if (Array.IndexOf(ShellClasses, Native.GetClass(fg)) >= 0) return null;
        if (!Native.GetWindowRect(fg, out var r)) return null;

        IntPtr mon = Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>()
        };
        if (!Native.GetMonitorInfo(mon, ref mi)) return null;

        bool covers = r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top
                   && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
        bool zoomed = Native.IsZoomed(fg);
        // Görev çubuğu otomatik gizliyken ekranı kaplayan (başlık çubuklu) pencere tam ekran değildir.
        // Gerçek tam ekran (oyun, F11, video) başlıksızdır ya da hiç büyütülmemiş bir penceredir.
        long style = Native.GetWindowLongPtr(fg, Native.GWL_STYLE).ToInt64();
        bool hasCaption = (style & WS_CAPTION) == WS_CAPTION;
        bool full = covers && !(zoomed && hasCaption);

        return new ForegroundInfo
        {
            Monitor = mi.rcMonitor,
            Fullscreen = full,
            Maximized = zoomed
        };
    }
}
