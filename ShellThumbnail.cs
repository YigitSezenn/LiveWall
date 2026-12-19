using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace LiveWall;

/// <summary>
/// Windows'un kendi küçük resim önbelleğini kullanır (Gezgin'deki önizlemeyle aynı).
/// Ek kütüphane gerekmez, video ve resimler için çalışır.
/// </summary>
internal static class ShellThumbnail
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx; public int cy; }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        string path, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private const int SIIGBF_THUMBNAILONLY = 0x08;

    public static BitmapSource? Get(string path, int width, int height)
    {
        IShellItemImageFactory? factory = null;
        try
        {
            Guid iid = new("BCC18B79-BA16-442F-80C4-8A59C30C463B");
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);

            var size = new SIZE { cx = width, cy = height };
            if (factory.GetImage(size, SIIGBF_THUMBNAILONLY, out IntPtr hbm) != 0 || hbm == IntPtr.Zero)
                if (factory.GetImage(size, 0, out hbm) != 0 || hbm == IntPtr.Zero)
                    return null;

            try
            {
                var src = Imaging.CreateBitmapSourceFromHBitmap(
                    hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally
            {
                DeleteObject(hbm);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (factory != null) Marshal.ReleaseComObject(factory);
        }
    }
}
