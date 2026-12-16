using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AnnotateToAgent;

// Usage: AnnotateToAgent.Tests [--clipboard] [--bot dry|live [--agent bot|dots] [--note "<text>"]]
//        [--project <review json> <sha256>]
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        try
        {
            if (args is ["--leave-draft", var folder])
            {
                LeaveDraft(folder);
                return 17;
            }
            Capture();
            MoveAndRecover();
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
                    HandoffThread(editor, mode == "live", Value(args, "--agent") ?? "bot");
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

    private static RoutedEventArgs Click() => new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent);

    private static Editor OpenEditor(BitmapSource image, AnnotationDraft? draft = null)
    {
        var editor = new Editor(image, Handoff.Load(), null, draft: draft)
        {
            ShowActivated = false, ShowInTaskbar = false, Topmost = false,
            Left = -30000, Top = -30000, Width = 800, Height = 500, CloseAfterExport = false
        };
        editor.Show();
        PumpUntil(() => editor.IsLoaded);
        return editor;
    }

    private static Stroke Line(params StylusPoint[] points) =>
        new(new StylusPointCollection(points));

    private static void LeaveDraft(string folder)
    {
        var editor = OpenEditor(Solid(1600, 1000, 96, 40), new AnnotationDraft(folder));
        editor.Markup.Strokes.Add(Line(new(200, 200), new(400, 200)));
        editor.Markup.Strokes.Add(Line(new(200, 230), new(400, 230)));
        var linked = editor.AddNote(new Point(700, 300));
        linked.Text.Text = "Keep this mark.\nSecond line.";
        editor.HandButton.RaiseEvent(Click()); // checkpoints the text and ink before disabling ink
        Check(editor.BeginDrag(editor.Markup, new Point(300, 206)), "Move should grab a nearby ink stroke.");
        editor.DragTo(new Point(420, 286));
        editor.FinishDrag();
        PumpUntil(() => !editor.HandMode);
        Check(editor.Markup.Strokes.Count == 2 && editor.Markup.Strokes[0].StylusPoints[0].X == 320
            && editor.Markup.Strokes[1].StylusPoints[0].Y == 310, "The whole linked mark should move together.");
        Environment.Exit(17); // no Window.Closing, just as when a crash kills the process
    }

    private static void MoveAndRecover()
    {
        var folder = Directory.CreateTempSubdirectory("annotate-draft-test-");
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            start.ArgumentList.Add("--leave-draft");
            start.ArgumentList.Add(folder.FullName);
            using var writer = Process.Start(start)!;
            if (!writer.WaitForExit(15000))
            {
                writer.Kill();
                throw new InvalidOperationException("The draft writer did not exit.");
            }
            Check(writer.ExitCode == 17, $"The draft writer did not reach its abrupt exit ({writer.ExitCode}).");
            // A failed write may leave a partial file beside the committed draft.
            File.WriteAllText(Path.Combine(folder.FullName, "state.zip.partial"), "interrupted");
            using var draft = new AnnotationDraft(folder.FullName);
            var editor = Editor.Recover(draft, Handoff.Load(), null);
            try
            {
                editor.ShowActivated = editor.ShowInTaskbar = editor.Topmost = false;
                editor.Left = editor.Top = -30000;
                editor.Width = 800;
                editor.Height = 500;
                editor.Show();
                PumpUntil(() => editor.IsLoaded && editor.Notes[0].Box.ActualWidth > 0);
                var linked = editor.Notes.Single();
                Check(linked.Text.Text == "Keep this mark.\nSecond line." && linked.Position == new Point(700, 300),
                    "Reopen must restore editable note text and position.");
                Check(editor.Markup.Strokes.Count == 2 && linked.Strokes.SequenceEqual(editor.Markup.Strokes)
                      && Math.Abs(linked.Strokes[0].StylusPoints[0].X - 320) < 1,
                    "Reopen must restore moved ink and keep both strokes linked to their note.");
                Check(Pixel((BitmapSource)editor.Screenshot.Source, 1200, 800) == (0, 0, 40),
                    "Reopen must use the original screenshot pixels.");

                for (var i = 0; i < 25; i++)
                {
                    editor.HandButton.RaiseEvent(Click());
                    Check(editor.HandMode && editor.Markup.EditingModeInverted == System.Windows.Controls.InkCanvasEditingMode.None,
                        "An inverted pen must not erase while Move is active.");
                    Check(!editor.BeginDrag(editor.Markup, new Point(1200, 550)), "Empty space should leave ink in place.");
                    editor.RedInk.RaiseEvent(Click());
                    Check(!editor.HandMode && linked.Text.IsHitTestVisible, "Paint should restore ink and note text input.");
                }

                editor.HandButton.RaiseEvent(Click());
                Check(editor.BeginDrag(linked.Box, new Point(750, 375)), "Move should grab the body of a note.");
                var origin = linked.Position;
                editor.DragTo(new Point(800, 400));
                editor.FinishDrag();
                PumpUntil(() => !editor.HandMode);
                Check(linked.Position == origin + new Vector(50, 25), "Moving a note should keep the mark in place.");

                var x = linked.Strokes[0].StylusPoints[0].X;
                editor.HandButton.RaiseEvent(Click());
                Check(editor.BeginDrag(editor.Markup, new Point(400, 282)), "Recovered ink should still be movable.");
                editor.DragTo(new Point(450, 320));
                editor.FinishDrag();
                PumpUntil(() => !editor.HandMode);
                editor.UndoButton.RaiseEvent(Click());
                Check(Math.Abs(linked.Strokes[0].StylusPoints[0].X - x) < 0.1, "Undo should restore the mark's position.");
            }
            finally { editor.DiscardForTest(); editor.Close(); }
            Check(!folder.Exists || !Directory.Exists(folder.FullName), "Closing a discarded annotation should clear its draft.");
            Console.WriteLine("PASS 25 Move/Paint cycles, linked ink and note drags, ink move undo, editable recovery after process exit.");
        }
        finally { if (Directory.Exists(folder.FullName)) Directory.Delete(folder.FullName, recursive: true); }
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
        var editor = OpenEditor(Solid(1600, 1000, 96, 40));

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

        editor.HandButton.RaiseEvent(Click());
        Check(editor.HandMode && editor.Markup.EditingMode == System.Windows.Controls.InkCanvasEditingMode.None
            && editor.Notes.All(n => !n.Text.IsHitTestVisible), "The hand tool must stop ink and let notes be grabbed anywhere.");
        editor.GreenInk.IsChecked = true;
        editor.GreenInk.RaiseEvent(Click());
        Check(!editor.HandMode && editor.Markup.EditingMode == System.Windows.Controls.InkCanvasEditingMode.Ink
            && editor.Notes.All(n => n.Text.IsHitTestVisible), "Picking a colour must leave the hand tool.");
        editor.HandButton.RaiseEvent(Click());
        editor.GreenInk.RaiseEvent(Click()); // tapping the colour that is already selected must also return to drawing
        Check(!editor.HandMode && editor.Markup.EditingMode == System.Windows.Controls.InkCanvasEditingMode.Ink,
            "Tapping the selected colour must leave the hand tool.");
        editor.HandButton.RaiseEvent(Click());
        editor.HandButton.RaiseEvent(Click());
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

    private static void HandoffThread(Editor editor, bool live, string agent)
    {
        var handoff = Handoff.Load();
        var notes = editor.NoteRecords();
        var png = editor.RenderPng();
        var source = editor.Screenshot.Source as BitmapSource ?? throw new InvalidOperationException();
        T Wait<T>(Func<Task<T>> work) => Task.Run(work).GetAwaiter().GetResult();

        // Offline: an unreachable image host must leave the hand-off waiting, never send it without the image.
        var offline = Export.Save(null, source, notes, png);
        Outbox.Enqueue(handoff with { Host = "unreachable-test-host" }, offline, notes, null, agent);
        var (result, message) = Wait(() => Outbox.TrySend(offline.Folder));
        var held = Outbox.Read(offline.Folder)!;
        Check(result == SendResult.Queued && held.Stage == "queued" && held.Attempts == 1,
            $"An unreachable image host must keep the hand-off queued ({result}, {held.Stage}).");
        Directory.Delete(offline.Folder, recursive: true);
        Console.WriteLine($"PASS Offline: held on this PC, nothing sent ({message}).");

        var export = Export.Save(null, source, notes, png);
        Outbox.Enqueue(handoff, export, notes, null, agent);
        (result, message) = Wait(() => Outbox.TrySend(export.Folder, dryRun: !live));
        var entry = Outbox.Read(export.Folder)!;
        Check(entry.Agent == agent && (agent == "bot" || entry.InboxCommand == handoff.InboxCommand),
            "The outbox entry lost its agent.");
        if (!live)
        {
            var payload = JsonDocument.Parse(File.ReadAllText(Path.Combine(export.Folder, "bot-payload.json"))).RootElement;
            Check(entry.Stage == "uploaded" && payload.GetProperty("kind").GetString() == "annotation"
                && payload.GetProperty("exportId").GetString() == export.Id
                && payload.GetProperty("image").GetString() == handoff.ImageLocation(export)
                && payload.GetProperty("request").GetString()!.Contains("Notes:"), "Bot payload is incomplete.");
            Console.WriteLine($"PASS Image parked on {handoff.Host}, payload ready for {Handoff.Name(agent)}: {message}");
        }
        else
        {
            Check(result == SendResult.Sent && entry.Stage == "sent", $"Live send did not finish: {message}");
            Console.WriteLine($"PASS {message} (export {export.Id}).");
        }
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
