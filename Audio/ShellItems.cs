using System.Runtime.InteropServices;

namespace Zonix.Audio;

/// <summary>Asks the Windows shell (Explorer) for the names and icons of programs and Store apps.</summary>
internal static class ShellItems
{
    /// <summary>Raw image pixels: blue, green, red, alpha, starting at the top row.</summary>
    public sealed record Pixels(int Width, int Height, byte[] Data);

    public static string? GetDisplayName(string shellPath)
    {
        var id = typeof(IShellItem).GUID;
        if (SHCreateItemFromParsingName(shellPath, 0, ref id, out var item) != 0)
            return null;

        try
        {
            if (((IShellItem)item).GetDisplayName(0, out var text) != 0)
                return null;

            var name = Marshal.PtrToStringUni(text);
            Marshal.FreeCoTaskMem(text);
            return name;
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    public static Pixels? GetIcon(string shellPath, int size)
    {
        var id = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(shellPath, 0, ref id, out var item) != 0)
            return null;

        nint bitmap = 0;
        try
        {
            const int iconOnly = 0x4;
            var hr = ((IShellItemImageFactory)item).GetImage(new Size { Width = size, Height = size }, iconOnly, out bitmap);
            return hr == 0 ? ReadPixels(bitmap) : null;
        }
        finally
        {
            if (bitmap != 0)
                DeleteObject(bitmap);
            Marshal.ReleaseComObject(item);
        }
    }

    private static Pixels? ReadPixels(nint bitmap)
    {
        if (GetObject(bitmap, Marshal.SizeOf<Bitmap>(), out var info) == 0 || info.Width <= 0 || info.Height <= 0)
            return null;

        var header = new BitmapInfo
        {
            Size = 40,
            Width = info.Width,
            Height = -info.Height, // Negative means "top row first".
            Planes = 1,
            BitCount = 32,
        };
        var data = new byte[info.Width * info.Height * 4];
        var screen = GetDC(0);
        try
        {
            return GetDIBits(screen, bitmap, 0, (uint)info.Height, data, ref header, 0) != 0
                ? new Pixels(info.Width, info.Height, data)
                : null;
        }
        finally
        {
            ReleaseDC(0, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public nint Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ColorsUsed;
        public uint ColorsImportant;
        public uint Palette; // Room for the one palette entry the Windows structure declares.
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint context, ref Guid handler, ref Guid id, out nint result);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint kind, out nint name);
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, int flags, out nint bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string path, nint context, ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object item);

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObject(nint handle, int size, out Bitmap info);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(
        nint dc, nint bitmap, uint firstLine, uint lines, byte[] data, ref BitmapInfo info, uint usage);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint handle);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint dc);
}
