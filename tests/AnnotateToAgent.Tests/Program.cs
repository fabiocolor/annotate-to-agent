using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AnnotateToAgent;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        var folder = Path.Combine(Path.GetTempPath(), $"annotate-test-{Guid.NewGuid():N}");
        try
        {
            if (args.Length == 3 && args[0] == "--image-review")
            {
                ReviewUi(args[1], args[2]);
                return 0;
            }
            Capture();
            Ink();
            using var destinations = new Destinations();
            DeliveryUi(folder, destinations, args.Contains("--clipboard"));
            Task.Run(() => Mcp(folder)).GetAwaiter().GetResult();
            Task.Run(() => SecretCommand(folder)).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            app.Shutdown();
            if (Directory.Exists(folder))
            {
                foreach (var path in Directory.EnumerateFiles(folder)) File.Delete(path);
                Directory.Delete(folder);
            }
        }
    }

    private static void ReviewUi(string config, string expectedSha256)
    {
        const string notes = "Surface verification only — retain green, revise red.";
        var project = ReviewProject.Load(config);
        var source = project.Fetch().GetAwaiter().GetResult();
        Check(source.Sha256 == expectedSha256, "The shortcut fetched the wrong source bytes.");
        using var destinations = new Destinations();
        var editor = new Editor(source.Image, new AnnotationStore("unused"), destinations, review: source)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Opacity = 0
        };
        try
        {
            editor.Show();
            PumpUntil(() => editor.IsLoaded);
            Click(editor.ZoomButton);
            Check(editor.ImageScroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto,
                "Zoom should allow scrolling the native-resolution canvas.");
            Click(editor.ZoomButton);
            editor.RequestBox.Text = notes;
            foreach (var (color, y) in new[] { (Colors.Red, 40), (Colors.LimeGreen, 70) })
            {
                var attributes = new DrawingAttributes { Color = color, Width = 12, Height = 12 };
                editor.Markup.Strokes.Add(new Stroke(
                    new StylusPointCollection([new StylusPoint(30, y), new StylusPoint(100, y)]), attributes));
            }
            Click(editor.ChooseButton);
            PumpUntil(() => editor.ChooseButton.IsEnabled, TimeSpan.FromSeconds(45));
            Check(editor.Status.Text == $"Saved on {project.Host} and this PC.", editor.Status.Text);
            Console.WriteLine("PASS Fetch, image editor zoom, red and green ink, Unicode notes and SFTP save.");
            Click(editor.ChooseButton);
            PumpUntil(() => editor.ChooseButton.IsEnabled, TimeSpan.FromSeconds(45));
            Check(editor.Status.Text == $"Saved on {project.Host} and this PC.", editor.Status.Text);
            Console.WriteLine("PASS Save retry after a completed upload.");
        }
        finally
        {
            editor.Markup.Strokes.Clear();
            editor.RequestBox.Clear();
            editor.Close();
        }
    }

    private static void Capture()
    {
        Check(AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), new IntPtr(-4)),
            "The executable must start in per-monitor v2 mode.");
        var monitors = new FrozenDesktop([
            new FrozenMonitor(new Int32Rect(-100, -20, 100, 80), Solid(100, 80, 96, 190)),
            new FrozenMonitor(new Int32Rect(0, 0, 150, 100), Solid(150, 100, 144, 80))
        ]);
        var rectangle = FrozenDesktop.Between((19, 24), (-20, -5));
        var crop = monitors.Crop(rectangle);
        Check(crop.PixelWidth == 40 && crop.PixelHeight == 30, "Expected inclusive physical dimensions.");
        Check(BlueAt(crop, 0, 0) == 190 && BlueAt(crop, 20, 0) == 0 &&
            BlueAt(crop, 19, 5) == 190 && BlueAt(crop, 20, 5) == 80,
            "Cross-monitor crop with a negative origin, staggered displays and mixed DPI must preserve physical pixels.");
        Console.WriteLine("PASS PerMonitorV2 manifest and synthetic 100%/150% cross-monitor pixel crop.");

        try
        {
            var desktop = FrozenDesktop.Capture();
            Check(desktop.Monitors.Count > 0 && desktop.Monitors.All(m =>
                m.Bounds.Width == m.Image.PixelWidth && m.Bounds.Height == m.Image.PixelHeight),
                "Native GDI capture dimensions should match physical monitor bounds.");
            Console.WriteLine($"PASS Native GDI capture on {desktop.Monitors.Count} Windows display(s).");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is 5 or 6)
        {
            Console.WriteLine($"SKIP Native GDI capture requires the unlocked input desktop (Win32 {ex.NativeErrorCode}).");
        }
    }

    private static void Ink()
    {
        var image = Solid(50, 30, 144, 20);
        var attributes = new DrawingAttributes { Width = 10, Height = 10, Color = Colors.Red, IgnorePressure = false };
        var low = new Stroke(new StylusPointCollection([new StylusPoint(7, 15, 0.1f), new StylusPoint(17, 15, 0.1f)]), attributes);
        var high = new Stroke(new StylusPointCollection([new StylusPoint(33, 15, 0.9f), new StylusPoint(43, 15, 0.9f)]), attributes);
        using var bytes = new MemoryStream();
        Editor.RenderPng(image, [low, high], bytes);
        bytes.Position = 0;
        var png = BitmapFrame.Create(bytes, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Check(png.PixelWidth == 50 && png.PixelHeight == 30, "PNG output must use physical pixels.");
        var lowPixels = RedPixels(png, 0, 25);
        var highPixels = RedPixels(png, 25, 50);
        Check(high.GetBounds().Height > low.GetBounds().Height, "WPF must generate wider geometry with higher pressure.");
        if (lowPixels == 0 && highPixels == 0 && BlueAt(new FormatConvertedBitmap(png, PixelFormats.Bgra32, null, 0), 0, 0) == 0)
            Console.WriteLine("SKIP Pixel-level pressure assertion because desktop rendering returned an empty bitmap.");
        else
        {
            Check(lowPixels > 0 && highPixels > lowPixels,
                $"Both strokes must render, with more pixels at higher pressure ({highPixels} vs {lowPixels} pixels).");
            Console.WriteLine($"PASS PNG ink pixels: {lowPixels} at light pressure, {highPixels} at heavy pressure.");
        }
        Console.WriteLine("PASS WPF pressure geometry and PNG physical dimensions.");
    }

    private static void DeliveryUi(string folder, Destinations destinations, bool paste)
    {
        using var handler = new FakeHttp(async (request, cancellation) =>
        {
            if (request.Headers.Authorization?.ToString() != "Bearer test-fixture")
                throw new InvalidOperationException("Webhook Authorization header differed from the store value.");
            if (request.Content is null) throw new InvalidOperationException("Webhook JSON was missing.");
            using var data = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellation));
            var body = data.RootElement;
            Check(body.GetProperty("kind").GetString() == "annotation"
                && body.GetProperty("request").GetString() == "Dicción Ω"
                && !body.TryGetProperty("threadId", out _)
                && body.GetProperty("image").GetProperty("kind").GetString() == "linked-path",
                "Webhook contract was not followed.");
            if (request.RequestUri!.AbsolutePath == "/timeout") await Task.Delay(Timeout.Infinite, cancellation);
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        });
        using var http = new HttpClient(handler);
        var passes = new List<Draft>();
        var editor = new Editor(Solid(100, 80, 96, 0), new AnnotationStore(folder), destinations,
            async (draft, text) =>
            {
                passes.Add(draft);
                var image = new ImageLocator("linked-path", draft.Path, "image/png", new FileInfo(draft.Path).Length, draft.ExpiresAt);
                var payload = new AnnotationPayload("t3code", "annotation", "test", "env-fixture",
                    text, draft.Id, DateTimeOffset.UtcNow, image);
                var uri = new Uri(passes.Count == 1 ? "https://example.invalid/rejected" : "https://example.invalid/timeout");
                await new Webhook(http, TimeSpan.FromMilliseconds(350)).Send(uri, "Bearer test-fixture", payload);
            });
        try
        {
            editor.Show();
            editor.Activate();
            PumpUntil(() => editor.IsLoaded);
            var box = editor.RequestBox;
            if (paste)
            {
                var previous = Clipboard.GetDataObject();
                Clipboard.SetText("Dicción Ω");
                var testSequence = GetClipboardSequenceNumber();
                try
                {
                    Check(ApplicationCommands.Paste.CanExecute(null, box), "WPF paste is unavailable.");
                    ApplicationCommands.Paste.Execute(null, box);
                    Check(box.Text == "Dicción Ω", "The Unicode clipboard paste did not reach the real editor TextBox.");
                    Console.WriteLine("PASS Unicode clipboard paste through the WPF editor TextBox.");
                }
                finally
                {
                    if (GetClipboardSequenceNumber() == testSequence)
                    {
                        if (previous is null) Clipboard.Clear();
                        else Clipboard.SetDataObject(previous, true);
                    }
                }
            }
            else
            {
                box.Text = "Dicción Ω";
                Console.WriteLine("SKIP Clipboard test is opt-in with --clipboard.");
            }

            var stroke = new Stroke(new StylusPointCollection([new StylusPoint(8, 8)]));
            editor.Markup.Strokes.Add(stroke);
            editor.Markup.Strokes.Remove(stroke);
            Click(editor.UndoButton);
            Check(editor.Markup.Strokes.Contains(stroke), "Undo should restore an erased stroke.");
            Click(editor.UndoButton);
            Check(editor.Markup.Strokes.Count == 0, "Undo should remove a freshly drawn stroke.");
            Console.WriteLine("PASS Undo drawing and stroke erasure.");

            Click(editor.ChooseButton);
            editor.NewThread.IsChecked = true;
            Click(editor.DeliverButton);
            PumpUntil(() => editor.Status.Text.Contains("HTTP 502", StringComparison.Ordinal));
            Check(editor.IsVisible && editor.DeliverButton.IsEnabled && File.Exists(passes[0].Path),
                "HTTP 502 must leave the visible UI and its draft ready for retry.");
            Click(editor.DeliverButton);
            PumpUntil(() => editor.Status.Text.Contains("timed out", StringComparison.Ordinal));
            Check(editor.IsVisible && editor.DeliverButton.IsEnabled && passes[0] == passes[1] &&
                File.Exists(passes[0].Path) && box.Text == "Dicción Ω", "Timeout must leave the same draft ready for retry.");
            File.SetLastWriteTimeUtc(passes[0].Path, DateTime.UtcNow.AddHours(-25));
            new AnnotationStore(folder).Sweep();
            Check(!File.Exists(passes[0].Path), "Expired annotation should be swept.");
            Console.WriteLine("PASS Visible HTTP 502 and timeout, retained message and PNG, stable retry ID, and 24-hour cleanup.");
        }
        finally
        {
            editor.RequestBox.Clear();
            editor.Markup.Strokes.Clear();
            editor.Close();
        }
    }

    private static async Task Mcp(string folder)
    {
        var seen = new List<string>();
        var draft = new AnnotationStore(folder).Save(output => output.Write([137, 80, 78, 71]));
        string? challenge = null;
        using var handler = new FakeHttp(async (request, cancellation) =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/oauth/mcp/register":
                    using (var registration = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellation)))
                        Check(registration.RootElement.GetProperty("redirect_uris")[0].GetString()!
                            .StartsWith("http://127.0.0.1:", StringComparison.Ordinal), "OAuth must register a loopback callback.");
                    return Json(HttpStatusCode.Created, """{"client_id":"fixture"}""");
                case "/oauth/mcp/token":
                    var form = System.Web.HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(cancellation));
                    var digest = System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!));
                    Check(form["code"] == "test-code" && challenge == Convert.ToBase64String(digest)
                        .TrimEnd('=').Replace('+', '-').Replace('/', '_'), "OAuth token exchange did not use the PKCE verifier.");
                    return Json(HttpStatusCode.OK, """{"access_token":"mcp-fixture","scope":"orchestration:read orchestration:operate"}""");
                case "/api/attachments/upload/fixture":
                    Check(request.Headers.Authorization is null && request.Content!.Headers.ContentType?.MediaType == "image/png"
                        && (await request.Content.ReadAsByteArrayAsync(cancellation)).SequenceEqual(new byte[] { 137, 80, 78, 71 }),
                        "Upload must send the exact bytes through the signed URL.");
                    seen.Add("upload bytes");
                    return new HttpResponseMessage(HttpStatusCode.OK);
            }
            Check(request.Headers.Authorization?.Parameter == "mcp-fixture", "MCP bearer is missing.");
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellation));
            var rpc = json.RootElement;
            var method = rpc.GetProperty("method").GetString()!;
            seen.Add(method);
            if (method != "initialize")
                Check(request.Headers.GetValues("Mcp-Session-Id").Single() == "fixture-session", "MCP session ID changed.");
            if (method == "notifications/initialized") return new HttpResponseMessage(HttpStatusCode.Accepted);
            var id = rpc.GetProperty("id").GetInt32();
            if (method == "initialize")
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$$$"""{"jsonrpc":"2.0","id":{{{{id}}}},"result":{"protocolVersion":"2025-03-26"}}""",
                        Encoding.UTF8, "application/json")
                };
                response.Headers.Add("Mcp-Session-Id", "fixture-session");
                return response;
            }
            var arguments = rpc.GetProperty("params").GetProperty("arguments");
            var tool = rpc.GetProperty("params").GetProperty("name").GetString()!;
            seen.Add(tool);
            var result = tool switch
            {
                "t3_thread_list" => """{"threads":[{"threadId":"thread-1","title":"Test thread","projectId":"project-1"}]}""",
                "t3_attachment_prepare_upload" when arguments.GetProperty("upload").GetProperty("sizeBytes").GetInt64() == 4
                    => """{"attachmentId":"img-1","relativeUrl":"/api/attachments/upload/fixture"}""",
                "t3_thread_send_attachments" when arguments.GetProperty("threadId").GetString() == "thread-1"
                    && arguments.GetProperty("message").GetString() == "text for T3"
                    && arguments.GetProperty("attachments")[0].GetProperty("id").GetString() == "img-1" => "{}",
                _ => throw new InvalidOperationException("Unexpected T3 tool arguments.")
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("event: message\ndata: " +
                    $$$$"""{"jsonrpc":"2.0","id":{{{{id}}}},"result":{"structuredContent":{{{{result}}}}}}""" + "\n\n",
                    Encoding.UTF8, "text/event-stream")
            };
        });
        using var http = new HttpClient(handler);
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        Task<HttpResponseMessage>? callback = null;
        var client = new T3Client(http, new Uri("http://127.0.0.1:3773"), folder);
        await client.Connect(timeout.Token, approval =>
        {
            var fields = System.Web.HttpUtility.ParseQueryString(approval.Query);
            challenge = fields["code_challenge"];
            Check(fields["code_challenge_method"] == "S256", "Expected S256 PKCE.");
            callback = browser.GetAsync(fields["redirect_uri"] + "?code=test-code&state=" + fields["state"], timeout.Token);
        });
        using var callbackResponse = await callback!;
        Check(callbackResponse.IsSuccessStatusCode, "The OAuth browser callback did not complete.");
        var threads = await client.Recent();
        Check(threads.Count == 1 && threads[0].Title == "Test thread", "The picker did not receive recent threads.");
        await client.Send(threads[0], draft, "text for T3");
        Check(seen.SequenceEqual(["initialize", "notifications/initialized", "tools/call", "t3_thread_list",
            "initialize", "notifications/initialized", "tools/call", "t3_attachment_prepare_upload",
            "upload bytes", "tools/call", "t3_thread_send_attachments"]), "MCP upload/send sequence differed.");
        Console.WriteLine("PASS local OAuth callback, PKCE, DPAPI, and fixture MCP list, upload and send.");
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private static async Task SecretCommand(string folder)
    {
        var previous = Environment.GetEnvironmentVariable("ANNOTATE_SECRET_EXE");
        var path = Path.Combine(folder, "secret fixture.cmd");
        File.WriteAllText(path, "@echo off\r\nif \"%1 %2\"==\"get GROKBOT_WEBHOOK_AUTH\" (\r\n  echo Bearer test-fixture\r\n  exit /b 0\r\n)\r\nexit /b 1\r\n");
        try
        {
            Environment.SetEnvironmentVariable("ANNOTATE_SECRET_EXE", path);
            Check(await SecretStore.Get("GROKBOT_WEBHOOK_AUTH") == "Bearer test-fixture",
                "The Windows secret command did not supply the authorization value.");
            Console.WriteLine("PASS Runtime secret get via a user-space Windows command wrapper.");
        }
        finally { Environment.SetEnvironmentVariable("ANNOTATE_SECRET_EXE", previous); }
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

    private static byte BlueAt(BitmapSource source, int x, int y)
    {
        var sample = new byte[4];
        source.CopyPixels(new Int32Rect(x, y, 1, 1), sample, 4, 0);
        return sample[0];
    }

    private static int RedPixels(BitmapSource image, int start, int end)
    {
        var raw = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = (end - start) * 4;
        var pixels = new byte[stride * raw.PixelHeight];
        raw.CopyPixels(new Int32Rect(start, 0, end - start, raw.PixelHeight), pixels, stride, 0);
        return Enumerable.Range(0, pixels.Length / 4).Count(i => pixels[i * 4 + 2] > 128);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Check(bool okay, string message) { if (!okay) throw new InvalidOperationException(message); }

    [DllImport("user32")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] private static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32")] private static extern bool AreDpiAwarenessContextsEqual(IntPtr first, IntPtr second);
}

internal sealed class FakeHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        send(request, cancellationToken);
}
