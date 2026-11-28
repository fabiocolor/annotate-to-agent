using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AnnotateToAgent;

public partial class Editor : Window
{
    private readonly BitmapSource image;
    private readonly AnnotationStore store;
    private readonly Destinations destinations;
    private readonly Func<Draft, string, Task> sendNewThread;
    private readonly ReviewSource? review;
    private readonly Stack<(StrokeCollection Added, StrokeCollection Removed)> undo = new();
    private Draft? draft;
    private ReviewExport? reviewExport;
    private bool undoing;
    private bool busy;
    private bool delivered;

    internal Editor(BitmapSource image, AnnotationStore store, Destinations destinations,
        Func<Draft, string, Task>? sendNewThread = null, ReviewSource? review = null)
    {
        this.image = image;
        this.store = store;
        this.destinations = destinations;
        this.sendNewThread = sendNewThread ?? destinations.NewThread;
        this.review = review;
        InitializeComponent();
        Screenshot.Source = image;
        ImageLayer.Width = image.PixelWidth;
        ImageLayer.Height = image.PixelHeight;
        Markup.DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = Colors.Red, Width = 4, Height = 4, IgnorePressure = false, FitToCurve = true
        };
        Stylus.SetIsPressAndHoldEnabled(Markup, false);
        Stylus.SetIsFlicksEnabled(Markup, false);
        Markup.Strokes.StrokesChanged += (_, e) =>
        {
            if (!undoing) undo.Push((e.Added, e.Removed));
            UndoButton.IsEnabled = undo.Count > 0;
            InvalidateDraft();
        };
        Loaded += (_, _) => Dispatcher.BeginInvoke(() => Keyboard.Focus(RequestBox));
        RequestBox.TextChanged += (_, _) => InvalidateDraft();
        SetStatus("Draw on the image and dictate with Ctrl+Win.");
        if (review is not null)
        {
            Title = $"Annotate-to-Agent — {review.Name}";
            ChooseButton.Content = "Save review";
            ZoomButton.Visibility = Visibility.Visible;
        }
    }

    private void SetInkColor(object sender, SelectionChangedEventArgs e)
    {
        if (Markup is null) return;
        Markup.DefaultDrawingAttributes.Color = InkColor.SelectedIndex switch
        {
            1 => Colors.Yellow, 2 => Colors.White, 3 => Colors.Black, 4 => Colors.LimeGreen, _ => Colors.Red
        };
    }

    private void ToggleMode(object sender, RoutedEventArgs e)
    {
        var erasing = Markup.EditingMode == InkCanvasEditingMode.EraseByStroke;
        Markup.EditingMode = erasing ? InkCanvasEditingMode.Ink : InkCanvasEditingMode.EraseByStroke;
        ModeButton.Content = erasing ? "Erase" : "Draw";
    }

    private void Undo(object sender, RoutedEventArgs e)
    {
        if (!undo.TryPop(out var change)) return;
        undoing = true;
        try
        {
            Markup.Strokes.Remove(change.Added);
            Markup.Strokes.Add(change.Removed);
        }
        finally
        {
            undoing = false;
            UndoButton.IsEnabled = undo.Count > 0;
        }
    }

    private void ToggleZoom(object sender, RoutedEventArgs e)
    {
        var fit = ImageScroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto;
        var scrollbars = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        ImageScroll.HorizontalScrollBarVisibility = scrollbars;
        ImageScroll.VerticalScrollBarVisibility = scrollbars;
        ZoomButton.Content = fit ? "Zoom in" : "Fit image";
    }

    private async void Choose(object sender, RoutedEventArgs e)
    {
        if (review is not null)
        {
            if (Markup.Strokes.Count == 0 && string.IsNullOrWhiteSpace(RequestBox.Text))
            {
                SetStatus("Draw a mark or add a note first.", true);
                return;
            }
            await Run(async () =>
            {
                reviewExport ??= ReviewExport.Save(review, RequestBox.Text, Encode);
                if (review.Project is { } project)
                {
                    SetStatus("Sending saved review…");
                    await project.Deliver(reviewExport);
                    SetStatus($"Saved on {project.Host} and this PC.");
                }
                else
                {
                    SetStatus($"Saved in {reviewExport.Folder}");
                }
                delivered = true;
            });
            return;
        }

        Picker.Visibility = Visibility.Visible;
        ChooseButton.IsEnabled = false;
        Existing.Focus();
        if (Existing.IsChecked == true && Threads.Items.Count == 0) _ = LoadThreads();
    }

    private void Back(object sender, RoutedEventArgs e)
    {
        Picker.Visibility = Visibility.Collapsed;
        ChooseButton.IsEnabled = true;
        RequestBox.Focus();
    }

    private async void DestinationChanged(object sender, RoutedEventArgs e)
    {
        if (ThreadControls is null || busy) return;
        ThreadControls.Visibility = Existing.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (Existing.IsChecked == true && Threads.Items.Count == 0) await LoadThreads();
    }

    private async void Connect(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        SetStatus("Approve Annotate-to-Agent in the T3 browser window.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try { await destinations.T3.Connect(timeout.Token); }
        catch (OperationCanceledException)
        {
            throw new DeliveryException("T3 sign-in timed out. Select Connect to T3 to try again.");
        }
        await UpdateThreads();
    });

    private async void Refresh(object sender, RoutedEventArgs e) => await LoadThreads();

    private Task LoadThreads() => Run(UpdateThreads);

    private async Task UpdateThreads()
    {
        SetStatus("Loading recent T3 threads…");
        var previous = (Threads.SelectedItem as DestinationThread)?.Id;
        var threads = await destinations.T3.Recent();
        Threads.ItemsSource = threads;
        Threads.SelectedItem = threads.FirstOrDefault(t => t.Id == previous);
        SetStatus(threads.Count > 0 ? "Choose the thread to receive this annotation." : "No recent active threads were found.");
    }

    private async void Deliver(object sender, RoutedEventArgs e)
    {
        var thread = Threads.SelectedItem as DestinationThread;
        var existing = Existing.IsChecked == true;
        if (existing && thread is null)
        {
            SetStatus("Choose an existing thread first.", true);
            return;
        }
        if (!existing && NewThread.IsChecked != true)
        {
            SetStatus("Choose where to send the annotation.", true);
            return;
        }
        if (string.IsNullOrWhiteSpace(RequestBox.Text))
        {
            SetStatus("Type or dictate a message first.", true);
            RequestBox.Focus();
            return;
        }
        await Run(async () =>
        {
            if (draft is not null && (!File.Exists(draft.Path) || DateTimeOffset.UtcNow >= draft.ExpiresAt))
                InvalidateDraft();
            var message = RequestBox.Text;
            draft ??= store.Save(Encode);
            SetStatus("Sending annotation…");
            if (existing)
            {
                await destinations.T3.Send(thread!, draft, message);
                AnnotationStore.Delete(draft.Path);
            }
            else
            {
                await sendNewThread(draft, message);
                // The bot fetches the linked file asynchronously after the webhook accepts.
            }
            delivered = true;
        });
        if (delivered)
        {
            MessageBox.Show(this, existing ? "Sent to the T3 thread." : "Accepted by the webhook for T3 Bot.",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            Close();
        }
    }

    internal void Encode(Stream stream) => RenderPng(image, Markup.Strokes, stream);

    internal static void RenderPng(BitmapSource source, StrokeCollection strokes, Stream stream)
    {
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawImage(source, new Rect(0, 0, source.PixelWidth, source.PixelHeight));
            strokes.Draw(context);
        }
        var rendered = new RenderTargetBitmap(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rendered));
        encoder.Save(stream);
    }

    private void InvalidateDraft()
    {
        // A timed-out webhook might already have queued the former image. Keep its original locator until expiry.
        draft = null;
        if (review is not null)
        {
            reviewExport = null;
            delivered = false;
            SetStatus("Draw on the image and dictate with Ctrl+Win.");
        }
    }

    private async Task Run(Func<Task> operation)
    {
        if (busy) return;
        busy = true;
        ChooseButton.IsEnabled = false;
        Picker.IsEnabled = false;
        RequestBox.IsReadOnly = true;
        Markup.IsEnabled = false;
        ModeButton.IsEnabled = false;
        InkColor.IsEnabled = false;
        UndoButton.IsEnabled = false;
        try { await operation(); }
        catch (DeliveryException ex) { SetStatus(ex.Message, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or
            OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or
            System.ComponentModel.Win32Exception or System.Net.Sockets.SocketException)
        {
            SetStatus("The operation did not complete. Check the connection and try again. Your annotation is still open.", true);
        }
        finally
        {
            busy = false;
            ChooseButton.IsEnabled = Picker.Visibility != Visibility.Visible;
            Picker.IsEnabled = true;
            RequestBox.IsReadOnly = false;
            Markup.IsEnabled = true;
            ModeButton.IsEnabled = true;
            InkColor.IsEnabled = true;
            UndoButton.IsEnabled = undo.Count > 0;
        }
    }

    internal void SetStatus(string text, bool error = false)
    {
        Status.Text = text;
        Status.Foreground = error ? new SolidColorBrush(Color.FromRgb(255, 168, 161)) : Brushes.Gainsboro;
        if (UIElementAutomationPeer.FromElement(Status) is { } peer)
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (busy) { e.Cancel = true; return; }
        if (!delivered && (Markup.Strokes.Count > 0 || RequestBox.Text.Length > 0)
            && MessageBox.Show(this, "Discard this annotation?", Title,
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            e.Cancel = true;
        base.OnClosing(e);
    }
}
