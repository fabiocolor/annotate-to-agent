using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AnnotateToAgent;

// Usage: AnnotateToAgent.Tests [--clipboard] [--bot dry|live [--note "<text>"]] [--project <review json> <sha256>]
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        try
        {
            Capture();
            var editor = NotesUi();
            try
            {
                if (args.Contains("--clipboard")) ClipboardCopy(editor);
                if (Value(args, "--bot") is { } mode)
                {
                    if (Value(args, "--note") is { } note)
                    {
                        editor.Notes[0].Text.Text = note;
                        editor.Notes[1].Text.Text = "";
                    }
                    HandoffThread(editor, mode == "live");
                }
            }
            finally { editor.DiscardForTest(); editor.Close(); }
            if (Array.IndexOf(args, "--project") is var i and >= 0) ReviewProjectRoundTrip(args[i + 1], args[i + 2]);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally { app.Shutdown(); }
    }

    private static string? Value(string[] args, string name) =>
        Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

    private static void Capture()
    {
        Check(AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), new IntPtr(-4)),
            "The executable must start in per-monitor v2 mode.");
        try
        {
            var screen = System.Windows.Forms.Screen.PrimaryScreen!;
            var frozen = FrozenDesktop.CaptureScreen(screen);
            Check(frozen.Image.PixelWidth == screen.Bounds.Width && frozen.Image.PixelHeight == screen.Bounds.Height,
                "Screen capture must keep physical pixels.");
            Console.WriteLine($"PASS Native capture of the primary screen at {frozen.Image.PixelWidth}x{frozen.Image.PixelHeight}.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is 5 or 6)
        {
            Console.WriteLine($"SKIP Native capture requires the unlocked input desktop (Win32 {ex.NativeErrorCode}).");
        }
    }

    private static Editor NotesUi()
    {
        var editor = new Editor(Solid(1600, 1000, 96, 40), null)
        {
            ShowActivated = false, ShowInTaskbar = false, Topmost = false,
            Left = -30000, Top = -30000, Width = 800, Height = 500, CloseAfterExport = false
        };
        editor.Show();
        PumpUntil(() => editor.IsLoaded);

        var green = new DrawingAttributes { Color = Color.FromRgb(0x34, 0xC7, 0x59), Width = 14, Height = 14 };
        editor.Markup.Strokes.Add(new Stroke(new StylusPointCollection(
            [new StylusPoint(1100, 700), new StylusPoint(1500, 720)]), green));
        var red = new DrawingAttributes { Color = Color.FromRgb(0xFF, 0x3B, 0x30), Width = 14, Height = 14 };
        editor.Markup.Strokes.Add(new Stroke(new StylusPointCollection(
            [new StylusPoint(200, 200), new StylusPoint(500, 220), new StylusPoint(520, 400)]), red));
        var linked = editor.AddNote(new Point(900, 300));
        linked.Text.Text = "Make this title larger — ñ, “quotes”";
        var loose = editor.AddNote(new Point(100, 750));
        loose.Text.Text = "General: keep the colour palette.";
        PumpUntil(() => linked.Box.ActualWidth > 0 && loose.Box.ActualWidth > 0);

        var records = editor.NoteRecords();
        Check(records.Count == 2 && records[0].Number == 1 && records[0].Mark is { Width: > 300 }
            && records[0].Mark!.X + records[0].Mark!.Width < 600 && records[0].Color == "#FF3B30"
            && records[1].Mark is null, "Note 1 must link to the red mark only; note 2 must stand alone.");
        Check(linked.Leader.Visibility == Visibility.Visible && linked.Badge.Visibility == Visibility.Visible,
            "A linked note needs a badge and a leader line.");
        Check(Math.Abs(linked.Box.ActualWidth * 2 - 600) < 1 || linked.Box.ActualWidth == 300,
            "Note box keeps its design width.");

        var png = editor.RenderPng();
        File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "annotate-test-render.png"), png);
        using var stream = new MemoryStream(png);
        var rendered = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Check(rendered.PixelWidth == 1600 && rendered.PixelHeight == 1000, "Export must keep the capture size.");
        var (r, g, b) = Pixel(rendered, (int)records[0].X + 300, (int)records[0].Y + 180);
        Check(r > 220 && g > 220 && b > 220, $"Note box must render white ({r},{g},{b}).");
        (r, g, b) = Pixel(rendered, 350, 211);
        Check(r > 200 && g < 120, $"The red mark must render ({r},{g},{b}).");
        (r, g, b) = Pixel(rendered, 1400, 900);
        Check(r < 10 && b > 30, $"Untouched capture pixels must survive ({r},{g},{b}).");
        Console.WriteLine("PASS Mark + linked note 1 + standalone note 2, badge, leader, WYSIWYG PNG export.");

        var click = new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent);
        editor.HandButton.RaiseEvent(click);
        Check(editor.HandMode && editor.Markup.EditingMode == System.Windows.Controls.InkCanvasEditingMode.None
            && editor.Notes.All(n => !n.Text.IsHitTestVisible), "The hand tool must stop ink and let notes be grabbed anywhere.");
        editor.RedInk.IsChecked = false; editor.RedInk.IsChecked = true; // picking a colour returns to drawing
        Check(!editor.HandMode && editor.Markup.EditingMode == System.Windows.Controls.InkCanvasEditingMode.Ink
            && editor.Notes.All(n => n.Text.IsHitTestVisible), "Picking a colour must leave the hand tool.");
        editor.HandButton.RaiseEvent(click);
        editor.RedInk.RaiseEvent(click); // tapping the colour that is already selected must also return to drawing
        Check(!editor.HandMode && editor.Markup.EditingMode == System.Windows.Controls.InkCanvasEditingMode.Ink,
            "Tapping the selected colour must leave the hand tool.");
        editor.HandButton.RaiseEvent(click);
        editor.HandButton.RaiseEvent(click);
        Check(!editor.HandMode && editor.Markup.EditingMode == System.Windows.Controls.InkCanvasEditingMode.Ink,
            "Tapping ✋ Move again must return to drawing.");
        Console.WriteLine("PASS Hand tool: ink off and whole notes draggable; a colour (even the current one) or ✋ again returns to drawing.");
        return editor;
    }

    private static void ClipboardCopy(Editor editor)
    {
        var previous = Clipboard.GetDataObject();
        var keep = new DataObject();
        if (previous is not null)
            foreach (var format in previous.GetFormats(false))
                try { if (previous.GetData(format, false) is { } data) keep.SetData(format, data); } catch (COMException) { }
        try
        {
            ClipboardPng.SetPng(editor.RenderPng());
            Check(Clipboard.ContainsImage() && Clipboard.ContainsData("PNG"), "Clipboard needs PNG and bitmap formats.");
            var pasted = Clipboard.GetImage();
            Check(pasted is { PixelWidth: 1600 }, "Pasted bitmap has the wrong size.");
            Console.WriteLine("PASS Copy puts PNG + bitmap on the clipboard.");
        }
        finally
        {
            if (keep.GetFormats().Length > 0) Clipboard.SetDataObject(keep, true);
            else Clipboard.Clear();
        }
    }

    private static void HandoffThread(Editor editor, bool live)
    {
        var folder = Directory.CreateTempSubdirectory("annotate-handoff-test-");
        try
        {
            var export = new Export(folder.FullName, Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(Path.Combine(export.Folder, export.Png), editor.RenderPng());
            Outbox.Enqueue(export, editor.NoteRecords(), null);
            var before = Outbox.Read(export.Folder)!;
            T Wait<T>(Func<Task<T>> work) => Task.Run(work).GetAwaiter().GetResult();
            var attempts = 0;
            string? firstPost = null;
            const string fakeUrl = "https://example.test/annotation.png";
            var result = Wait(() => Outbox.TrySend(export.Folder,
                _ => throw new DeliveryException("Upload offline."), AnnotationThumbnail.Create,
                _ => throw new InvalidOperationException("Posted before upload.")));
            Check(result.Result == SendResult.Queued && Outbox.Read(export.Folder)!.Stage == "queued",
                "An offline upload must keep the annotation queued.");

            if (live)
            {
                var status = 0;
                result = Wait(() => Outbox.TrySend(export.Folder, DriveImageStore.Upload, AnnotationThumbnail.Create,
                    async json => status = await Webhook.Load().Send(json)));
                Check(result.Result == SendResult.Sent && status is >= 200 and < 300, result.Message);
                Console.WriteLine($"PASS Live webhook HTTP {status} (export {export.Id}).");
            }
            else
            {
                // A JIMINU-era record might already be marked uploaded or refused.
                var legacy = JsonSerializer.Deserialize<Outbox.Entry>(JsonSerializer.Serialize(before))! with { Stage = "failed" };
                File.WriteAllText(Path.Combine(export.Folder, "outbox.json"), JsonSerializer.Serialize(legacy));
                result = Wait(() => Outbox.TrySend(export.Folder, _ => Task.FromResult(fakeUrl), AnnotationThumbnail.Create,
                    json =>
                    {
                        firstPost = json;
                        attempts++;
                        throw new DeliveryException("@bot returned HTTP 400.");
                    }));
                Check(result.Result == SendResult.Queued && Outbox.Read(export.Folder)!.Stage == "uploaded",
                    "A non-2xx response must leave the finalized payload queued.");
                result = Wait(() => Outbox.TrySend(export.Folder,
                    _ => throw new InvalidOperationException("Uploaded twice."),
                    _ => throw new InvalidOperationException("Re-encoded thumbnail."),
                    json =>
                    {
                        Check(json == firstPost, "A retry must post the same bytes.");
                        attempts++;
                        return Task.CompletedTask;
                    }));
                Check(result.Result == SendResult.Sent && attempts == 2, "The webhook retry did not finish.");
                Console.WriteLine("PASS Offline upload, legacy outbox and identical retry after HTTP 400.");
            }

            var entry = Outbox.Read(export.Folder)!;
            using var document = JsonDocument.Parse(entry.Payload);
            var payload = document.RootElement;
            var image = payload.GetProperty("image");
            const string prefix = "data:image/jpeg;base64,";
            var data = image.GetString()!;
            Check(data.StartsWith(prefix, StringComparison.Ordinal), "The fallback is not JPEG.");
            var jpeg = Convert.FromBase64String(data[prefix.Length..]);
            using var bytes = new MemoryStream(jpeg);
            var decoded = new JpegBitmapDecoder(bytes, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var imageBytes = System.Text.Encoding.UTF8.GetByteCount(image.GetRawText());
            var url = payload.GetProperty("imageUrl").GetString()!;
            Check(imageBytes < 100_000 && jpeg.Length < 100_000 && decoded.Frames[0].PixelWidth <= 900
                && decoded.Frames[0].PixelHeight <= 900, "The JPEG fallback exceeds its dimensions or size limit.");
            Check(payload.GetProperty("kind").GetString() == "annotation" && payload.GetProperty("exportId").GetString() == export.Id
                && payload.GetProperty("threadTitle").GetString() == before.Title
                && payload.GetProperty("request").GetString()!.Contains(url)
                && payload.GetProperty("request").GetString()!.Contains("His notes:"), "Bot payload is incomplete.");
            Console.WriteLine($"PASS HTTPS image URL and JPEG ({jpeg.Length} bytes, {imageBytes} serialized field bytes).");
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void ReviewProjectRoundTrip(string config, string expectedSha256)
    {
        var project = ReviewProject.Load(config);
        var source = Task.Run(project.Fetch).GetAwaiter().GetResult();
        Check(source.Sha256 == expectedSha256, "The shortcut fetched the wrong source bytes.");
        Console.WriteLine($"PASS Review fetch of {source.Name} ({source.Image.PixelWidth}x{source.Image.PixelHeight}).");
    }

    private static void PumpUntil(Func<bool> done, TimeSpan? timeout = null)
    {
        var frame = new DispatcherFrame();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) =>
        {
            if (done() || clock.Elapsed > (timeout ?? TimeSpan.FromSeconds(5))) frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Check(done(), "The WPF editor did not reach the expected state.");
    }

    private static BitmapSource Solid(int width, int height, double dpi, byte blue)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4) pixels[i] = blue;
        return BitmapSource.Create(width, height, dpi, dpi, PixelFormats.Bgr32, null, pixels, width * 4);
    }

    private static (byte R, byte G, byte B) Pixel(BitmapSource source, int x, int y)
    {
        var raw = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var sample = new byte[4];
        raw.CopyPixels(new Int32Rect(x, y, 1, 1), sample, 4, 0);
        return (sample[2], sample[1], sample[0]);
    }

    private static void Check(bool okay, string message) { if (!okay) throw new InvalidOperationException(message); }

    [DllImport("user32")] private static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32")] private static extern bool AreDpiAwarenessContextsEqual(IntPtr first, IntPtr second);
}
