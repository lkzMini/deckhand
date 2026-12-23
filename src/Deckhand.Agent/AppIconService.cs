using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Deckhand.Core.Apps;

namespace Deckhand.Agent;

/// <summary>PNG icons of the listed apps: a custom image, or the one Windows shows for the program.</summary>
internal sealed class AppIconService(string iconsDirectory)
{
    private const int Size = 128;

    private readonly ConcurrentDictionary<string, AppIcon?> _cache = new(StringComparer.Ordinal);

    public AppIcon? Get(AppDefinition app) =>
        _cache.GetOrAdd(JsonSerializer.Serialize(new { app.Icon, app.Launch }), _ => Create(app));

    public string Import(string path)
    {
        using var source = Image.FromFile(path);
        var scale = Math.Min((float)Size / source.Width, (float)Size / source.Height);
        var width = source.Width * scale;
        var height = source.Height * scale;
        using var target = new Bitmap(Size, Size, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(target))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(source, (Size - width) / 2, (Size - height) / 2, width, height);
        }

        Directory.CreateDirectory(iconsDirectory);
        var name = Guid.NewGuid().ToString("N") + ".png";
        target.Save(Path.Combine(iconsDirectory, name), ImageFormat.Png);
        return name;
    }

    private AppIcon? Create(AppDefinition app)
    {
        try
        {
            var png = app.Icon.Length > 0 && File.Exists(Path.Combine(iconsDirectory, app.Icon))
                ? File.ReadAllBytes(Path.Combine(iconsDirectory, app.Icon))
                : app.Launch.Type switch
                {
                    AppLaunchKind.Msix => FromShell(@"shell:AppsFolder\" + app.Launch.Aumid),
                    AppLaunchKind.Squirrel => FromShell(FindSquirrelExe(app.Launch) ?? app.Launch.UpdateExe),
                    AppLaunchKind.Executable or AppLaunchKind.Command => FromShell(app.Launch.Path),
                    // Folders and links use the device's own symbol.
                    _ => null,
                };
            return png is null ? null : new AppIcon(Convert.ToHexString(SHA256.HashData(png))[..12], png);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException
            or ExternalException or ArgumentException or InvalidCastException)
        {
            return null;
        }
    }

    private static string? FindSquirrelExe(AppLaunchDefinition launch)
    {
        var root = Path.GetDirectoryName(launch.UpdateExe);
        return Directory.Exists(root)
            ? Directory.EnumerateDirectories(root)
                .Select(folder => Path.Combine(folder, launch.ProcessStart))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault()
            : null;
    }

    private static byte[]? FromShell(string parsingName)
    {
        var id = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref id, out var factory) != 0)
        {
            return null;
        }

        var handle = IntPtr.Zero;
        try
        {
            // Icon only, scaled up if needed.
            if (factory.GetImage(new NativeSize(Size, Size), 0x4 | 0x100, out handle) != 0
                || GetObject(handle, Marshal.SizeOf<DibSection>(), out var dib) == 0
                || dib.Bitmap.BitsPixel != 32 || dib.Bitmap.Bits == IntPtr.Zero)
            {
                return null;
            }

            // Image.FromHbitmap would drop the alpha channel, so wrap the pixels directly.
            using var view = new Bitmap(
                dib.Bitmap.Width,
                dib.Bitmap.Height,
                dib.Bitmap.WidthBytes,
                PixelFormat.Format32bppPArgb,
                dib.Bitmap.Bits);
            if (dib.Header.Height > 0)
            {
                view.RotateFlip(RotateFlipType.RotateNoneFlipY);
            }

            using var buffer = new MemoryStream();
            view.Save(buffer, ImageFormat.Png);
            return buffer.ToArray();
        }
        finally
        {
            if (handle != IntPtr.Zero)
            {
                DeleteObject(handle);
            }

            Marshal.FinalReleaseComObject(factory);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string name, IntPtr bindContext, ref Guid id, out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr handle, int size, out DibSection section);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeSize(int Width, int Height);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DibSection
    {
        public NativeBitmap Bitmap;
        public BitmapHeader Header;
        public uint Mask0;
        public uint Mask1;
        public uint Mask2;
        public IntPtr Section;
        public uint Offset;
    }
}
