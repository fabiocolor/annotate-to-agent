using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace AnnotateToAgent;

internal static class Entry
{
    private const string InstanceName = @"Local\AnnotateToAgent.v1";
    private const string InputWindow = "Annotate-to-Agent input";
    private static readonly uint ActivateMessage = RegisterWindowMessage("AnnotateToAgent.Capture.v1");

    [STAThread]
    private static int Main(string[] args)
    {
        // Use WPF's WISP stylus input. The optional WM_POINTER path crashed in PointerLogic on the Surface.
        AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.EnablePointerSupport", false);
        if (args.Length == 2 && args[0] is "--image" or "--project")
            return OpenReview(args[0], args[1]);

        using var instance = new Mutex(true, InstanceName, out var first);
        if (!first)
        {
            if (!args.Contains("--resident") && FindWindow(null, InputWindow) is var existing && existing != IntPtr.Zero)
            {
                GetWindowThreadProcessId(existing, out var process);
                AllowSetForegroundWindow(process);
                PostMessage(existing, ActivateMessage, IntPtr.Zero, IntPtr.Zero);
            }
            return 0;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var dispatcher = app.Dispatcher;
        using var messages = new HwndSource(new HwndSourceParameters(InputWindow)
        {
            WindowStyle = unchecked((int)0x80000000), Width = 0, Height = 0
        });
        using var menu = new Forms.ContextMenuStrip();
        using var tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application, Text = "Annotate-to-Agent",
            ContextMenuStrip = menu, Visible = true
        };

        Editor? editor = null;
        var handoff = Handoff.Load();
        void Capture()
        {
            if (editor is not null)
            {
                editor.Activate();
                return;
            }
            try
            {
                var screen = Forms.Screen.FromPoint(Forms.Cursor.Position);
                var bounds = screen.Bounds;
                editor = OfferDraft(null, handoff, new Int32Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height));
                if (editor is null)
                {
                    var frozen = FrozenDesktop.CaptureScreen(screen);
                    editor = new Editor(frozen.Image, handoff, frozen.Bounds);
                }
                editor.Closed += (_, _) => editor = null;
                editor.Show();
                editor.Activate();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
                or ExternalException or ArgumentException)
            {
                editor = null;
                MessageBox.Show("Windows could not capture this screen. Try again from an unlocked desktop.",
                    "Annotate-to-Agent", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        messages.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if ((uint)msg == ActivateMessage || (msg == 0x0312 && wParam == (IntPtr)1))
                dispatcher.BeginInvoke(Capture);
            return IntPtr.Zero;
        });
        // MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, VK_F12
        var registered = RegisterHotKey(messages.Handle, 1, 0x4006, 0x7B);
        menu.Items.Add(registered ? "Capture (Ctrl+Shift+F12)" : "Capture", null, (_, _) => Capture());
        menu.Items.Add("Exit", null, (_, _) =>
        {
            editor?.Close();
            if (editor is not null) return;
            app.Shutdown();
        });
        tray.DoubleClick += (_, _) => Capture();

        // Deliver annotations that were saved while offline: on start, every few minutes, on resume
        // from sleep and when a network comes back.
        var flushing = false;
        async void Flush()
        {
            if (flushing) return;
            flushing = true;
            try
            {
                var (sent, failed) = await Outbox.SendPending();
                if (sent > 0)
                    tray.ShowBalloonTip(4000, "Annotate-to-Agent",
                        sent == 1 ? "Sent a saved annotation." : $"Sent {sent} saved annotations.",
                        Forms.ToolTipIcon.Info);
                if (failed > 0)
                    tray.ShowBalloonTip(6000, "Annotate-to-Agent",
                        "A saved annotation was refused. It is still in the exports folder.", Forms.ToolTipIcon.Warning);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DeliveryException) { }
            finally { flushing = false; }
        }
        menu.Items.Insert(1, new Forms.ToolStripMenuItem("Send saved annotations now", null, (_, _) => Flush()));
        var retry = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
        retry.Tick += (_, _) => Flush();
        retry.Start();
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Resume)
                dispatcher.BeginInvoke(new Action(async () => { await Task.Delay(TimeSpan.FromSeconds(20)); Flush(); }));
        };
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += (_, e) =>
        {
            if (e.IsAvailable) dispatcher.BeginInvoke(new Action(async () => { await Task.Delay(TimeSpan.FromSeconds(10)); Flush(); }));
        };
        dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(Flush));
        if (!registered)
            tray.ShowBalloonTip(5000, "Annotate-to-Agent",
                "Ctrl+Shift+F12 is in use. Use the tray icon or pen button.", Forms.ToolTipIcon.Warning);

        if (!args.Contains("--resident")) dispatcher.BeginInvoke(Capture);
        try { return app.Run(); }
        finally
        {
            if (registered) UnregisterHotKey(messages.Handle, 1);
        }
    }

    private static int OpenReview(string mode, string path)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        try
        {
            var source = mode == "--project"
                ? ReviewProject.Load(path).Fetch().GetAwaiter().GetResult()
                : ReviewSource.Open(path);
            var screen = Forms.Screen.FromPoint(Forms.Cursor.Position).Bounds;
            var bounds = new Int32Rect(screen.X, screen.Y, screen.Width, screen.Height);
            var handoff = Handoff.Load();
            var editor = OfferDraft(source, handoff, bounds) ?? new Editor(source.Image, handoff, bounds, source);
            return app.Run(editor);
        }
        catch (Exception ex) when (ex is DeliveryException or IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or FormatException or System.Text.Json.JsonException
            or System.ComponentModel.Win32Exception)
        {
            var message = ex is DeliveryException ? ex.Message : "Could not open the image for review.";
            MessageBox.Show(message, "Open in Annotate", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    private static Editor? OfferDraft(ReviewSource? review, Handoff handoff, Int32Rect bounds)
    {
        AnnotationDraft? draft = null;
        try
        {
            draft = AnnotationDraft.Latest(review);
            if (draft is not null && MessageBox.Show(
                    "An unfinished annotation was saved. Reopen it? Choose No to start a new annotation and keep the draft.",
                    "Recover annotation", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                var editor = Editor.Recover(draft, handoff, bounds);
                draft = null; // The editor owns the draft until it closes.
                return editor;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            or ArgumentException or FormatException or NotSupportedException)
        {
            MessageBox.Show("Could not open the saved draft. Its files are still on this PC.",
                "Recover annotation", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { draft?.Dispose(); }
        return null;
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? className, string windowTitle);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32")] private static extern bool AllowSetForegroundWindow(uint process);
    [DllImport("user32")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
