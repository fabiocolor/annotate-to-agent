using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace AnnotateToAgent;

internal sealed class RegionPicker(FrozenDesktop desktop, Action<BitmapSource?> completed) : IDisposable
{
    private readonly List<Overlay> overlays = [];
    private (int X, int Y)? start;
    private bool closed;

    internal void Show()
    {
        var cursor = Forms.Cursor.Position;
        Overlay? active = null;
        foreach (var monitor in desktop.Monitors)
        {
            var window = new Overlay(monitor);
            overlays.Add(window);
            window.Closing += (_, e) =>
            {
                if (closed) return;
                e.Cancel = true;
                window.Dispatcher.BeginInvoke(() => { if (!closed) Finish(null); });
            };
            window.KeyDown += (_, e) => { if (e.Key == Key.Escape) Finish(null); };
            window.MouseLeftButtonDown += (_, e) =>
            {
                if (start.HasValue || !Mouse.Capture(window)) return;
                start = Position();
                Update();
                e.Handled = true;
            };
            window.MouseMove += (_, _) => { if (start.HasValue) Update(); };
            window.LostMouseCapture += (_, _) => { if (start.HasValue && !closed) Finish(null); };
            window.MouseLeftButtonUp += (_, e) =>
            {
                if (start is not { } anchor) return;
                start = null;
                Mouse.Capture(null);
                var selection = FrozenDesktop.Between(anchor, Position());
                if (selection.Width >= 4 && selection.Height >= 4)
                {
                    BitmapSource image;
                    try { image = desktop.Crop(selection); }
                    catch (Exception ex) when (ex is ArgumentException or OverflowException or OutOfMemoryException
                        or InvalidOperationException)
                    {
                        Finish(null);
                        MessageBox.Show("The selected region could not be opened. Try a smaller region.",
                            "Annotate-to-Agent", MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }
                    Finish(image);
                }
                else
                    foreach (var overlay in overlays) overlay.Surface.Selection = null;
                e.Handled = true;
            };
            window.Show();
            var b = monitor.Bounds;
            if (cursor.X >= b.X && cursor.X < b.X + b.Width && cursor.Y >= b.Y && cursor.Y < b.Y + b.Height)
                active = window;
        }
        (active ?? overlays.First()).Activate();
    }

    private static (int X, int Y) Position()
    {
        var p = Forms.Cursor.Position;
        return (p.X, p.Y);
    }

    private void Update()
    {
        if (start is not { } anchor) return;
        var selection = FrozenDesktop.Between(anchor, Position());
        foreach (var overlay in overlays) overlay.Surface.Selection = selection;
    }

    private void Finish(BitmapSource? image)
    {
        Dispose();
        completed(image);
    }

    public void Dispose()
    {
        closed = true;
        start = null;
        foreach (var overlay in overlays) overlay.Close();
        overlays.Clear();
    }

    private sealed class Overlay : Window
    {
        internal SelectionSurface Surface { get; }

        internal Overlay(FrozenMonitor monitor)
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Cursor = Cursors.Cross;
            Background = Brushes.Black;
            Stylus.SetIsPressAndHoldEnabled(this, false);
            Stylus.SetIsFlicksEnabled(this, false);
            Surface = new SelectionSurface(monitor);
            Content = Surface;
            var b = monitor.Bounds;
            // The initial HWND placement chooses the monitor. Reapply physical bounds after WPF shows it.
            void Place() => SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1),
                b.X, b.Y, b.Width, b.Height, 0x0010);
            SourceInitialized += (_, _) => Place();
            Loaded += (_, _) => Place();
        }

        [DllImport("user32")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after,
            int x, int y, int cx, int cy, uint flags);
    }

    internal sealed class SelectionSurface(FrozenMonitor monitor) : FrameworkElement
    {
        private Int32Rect? selection;
        private static readonly Brush Shade = new SolidColorBrush(Color.FromArgb(112, 0, 0, 0));
        internal Int32Rect? Selection
        {
            get => selection;
            set { selection = value; InvalidateVisual(); }
        }

        protected override void OnRender(DrawingContext drawing)
        {
            var canvas = new Rect(RenderSize);
            drawing.DrawImage(monitor.Image, canvas);
            var sourceScaleX = RenderSize.Width / monitor.Bounds.Width;
            var sourceScaleY = RenderSize.Height / monitor.Bounds.Height;
            var desktop = monitor.Bounds;
            var hit = Selection is { } region ? FrozenDesktop.Intersection(desktop, region) : default;
            if (hit.Width > 0 && hit.Height > 0)
            {
                drawing.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude,
                    new RectangleGeometry(canvas), new RectangleGeometry(new Rect(
                        (hit.X - desktop.X) * sourceScaleX, (hit.Y - desktop.Y) * sourceScaleY,
                        hit.Width * sourceScaleX, hit.Height * sourceScaleY))));
                drawing.DrawRectangle(Shade, null, canvas);
                drawing.Pop();
                return;
            }

            drawing.DrawRectangle(Shade, null, canvas);
            if (Selection.HasValue) return;
            var label = new FormattedText("Drag to capture a region  ·  Esc cancels",
                System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 16, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            drawing.DrawRoundedRectangle(Brushes.Black, null, new Rect(20, 20, label.Width + 24, 40), 6, 6);
            drawing.DrawText(label, new Point(32, 29));
        }
    }
}
