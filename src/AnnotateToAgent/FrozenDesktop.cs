using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace AnnotateToAgent;

internal sealed record FrozenMonitor(Int32Rect Bounds, BitmapSource Image);

internal sealed class FrozenDesktop(IReadOnlyList<FrozenMonitor> monitors)
{
    internal IReadOnlyList<FrozenMonitor> Monitors { get; } = monitors;

    internal static FrozenDesktop Capture() => new(Forms.Screen.AllScreens.Select(CaptureScreen).ToArray());

    internal static FrozenMonitor CaptureScreen(Forms.Screen screen)
    {
        var bounds = screen.Bounds;
        using var bitmap = new Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var source = GetDC(IntPtr.Zero);
            if (source == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            try
            {
                var target = graphics.GetHdc();
                try
                {
                    if (!BitBlt(target, 0, 0, bounds.Width, bounds.Height, source, bounds.X, bounds.Y, 0x40CC0020))
                        throw new System.ComponentModel.Win32Exception();
                }
                finally { graphics.ReleaseHdc(target); }
            }
            finally { ReleaseDC(IntPtr.Zero, source); }
        }

        var data = bitmap.LockBits(new Rectangle(System.Drawing.Point.Empty, bounds.Size),
            ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        try
        {
            var pixels = new byte[checked(bounds.Width * bounds.Height * 4)];
            for (var row = 0; row < bounds.Height; row++)
                Marshal.Copy(data.Scan0 + row * data.Stride, pixels, row * bounds.Width * 4, bounds.Width * 4);
            var image = BitmapSource.Create(bounds.Width, bounds.Height, 96, 96, PixelFormats.Bgr32,
                null, pixels, bounds.Width * 4);
            image.Freeze();
            return new FrozenMonitor(new Int32Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height), image);
        }
        finally { bitmap.UnlockBits(data); }
    }

    internal static Int32Rect Between((int X, int Y) start, (int X, int Y) end) =>
        new(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y),
            Math.Abs(start.X - end.X) + 1, Math.Abs(start.Y - end.Y) + 1);

    internal static Int32Rect Intersection(Int32Rect a, Int32Rect b)
    {
        var x = Math.Max(a.X, b.X);
        var y = Math.Max(a.Y, b.Y);
        return new Int32Rect(x, y,
            Math.Max(0, Math.Min(a.X + a.Width, b.X + b.Width) - x),
            Math.Max(0, Math.Min(a.Y + a.Height, b.Y + b.Height) - y));
    }

    internal BitmapSource Crop(Int32Rect selection)
    {
        var image = new WriteableBitmap(selection.Width, selection.Height, 96, 96, PixelFormats.Bgr32, null);
        foreach (var monitor in Monitors)
        {
            var hit = Intersection(selection, monitor.Bounds);
            if (hit.Width == 0 || hit.Height == 0) continue;
            var stride = checked(hit.Width * 4);
            var pixels = new byte[checked(hit.Height * stride)];
            monitor.Image.CopyPixels(new Int32Rect(hit.X - monitor.Bounds.X, hit.Y - monitor.Bounds.Y,
                hit.Width, hit.Height), pixels, stride, 0);
            image.WritePixels(new Int32Rect(hit.X - selection.X, hit.Y - selection.Y, hit.Width, hit.Height),
                pixels, stride, 0);
        }
        image.Freeze();
        return image;
    }

    [DllImport("user32", SetLastError = true)] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32", SetLastError = true)] private static extern bool BitBlt(IntPtr target,
        int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);
}
