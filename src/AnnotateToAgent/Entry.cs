using System.Runtime.InteropServices;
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
        AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.EnablePointerSupport", true);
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
        RegionPicker? picker = null;
        var store = new AnnotationStore(AppPaths.Images);
        using var destinations = new Destinations();
        void Capture()
        {
            if (editor is not null)
            {
                editor.Activate();
                return;
            }
            if (picker is not null) return;

            try
            {
                picker = new RegionPicker(FrozenDesktop.Capture(), image =>
                {
                    picker = null;
                    if (image is null) return;
                    editor = new Editor(image, store, destinations);
                    editor.Closed += (_, _) => editor = null;
                    editor.Show();
                    editor.Activate();
                });
                picker.Show();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
                or ExternalException or ArgumentException)
            {
                picker?.Dispose();
                picker = null;
                MessageBox.Show("Windows could not freeze this desktop. Try again from an unlocked desktop.",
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
            picker?.Dispose();
            app.Shutdown();
        });
        tray.DoubleClick += (_, _) => Capture();
        if (!registered)
            tray.ShowBalloonTip(5000, "Annotate-to-Agent",
                "Ctrl+Shift+F12 is in use. Use the tray icon or pen shortcut.", Forms.ToolTipIcon.Warning);

        var sweep = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        sweep.Tick += (_, _) => store.Sweep();
        store.Sweep();
        sweep.Start();
        if (!args.Contains("--resident")) dispatcher.BeginInvoke(Capture);
        try { return app.Run(); }
        finally
        {
            sweep.Stop();
            if (registered) UnregisterHotKey(messages.Handle, 1);
        }
    }

    private static int OpenReview(string mode, string path)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        using var destinations = new Destinations();
        try
        {
            var source = mode == "--project"
                ? ReviewProject.Load(path).Fetch().GetAwaiter().GetResult()
                : ReviewSource.Open(path);
            var editor = new Editor(source.Image, new AnnotationStore(AppPaths.Images), destinations,
                review: source);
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

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? className, string windowTitle);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32")] private static extern bool AllowSetForegroundWindow(uint process);
    [DllImport("user32")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
