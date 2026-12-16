using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AnnotateToAgent;

/// <summary>A numbered text note tied to the strokes drawn just before it.</summary>
internal sealed class Note
{
    internal required List<Stroke> Strokes { get; init; }
    internal required Color Color { get; init; }
    internal required Border Box { get; init; }
    internal required TextBox Text { get; init; }
    internal required TextBlock Number { get; init; }
    internal required FrameworkElement Controls { get; init; }
    internal required FrameworkElement Grip { get; init; }
    internal required FrameworkElement Header { get; init; }
    internal required Line Leader { get; init; }
    internal required Border Badge { get; init; }
    internal required TextBlock BadgeNumber { get; init; }
    internal Point Position { get; set; }
}

internal sealed record NoteRecord(int Number, string Text, string Color, double X, double Y, NoteMark? Mark);
internal sealed record NoteMark(double X, double Y, double Width, double Height);

public partial class Editor : Window
{
    private static readonly TimeSpan HoldForNote = TimeSpan.FromMilliseconds(600);
    // Strokes of one colour drawn within this gap of each other count as one mark.
    private static readonly TimeSpan MarkGap = TimeSpan.FromSeconds(3);
    private readonly BitmapSource image;
    private readonly Handoff handoff;
    private readonly Int32Rect? placement;
    private readonly ReviewSource? review;
    private readonly AnnotationDraft draft;
    private readonly DispatcherTimer draftTimer;
    private readonly Stack<(Stroke? Added, Action Revert)> undo = new();
    private readonly List<Stroke> pending = [];
    private readonly Dictionary<Stroke, long> drawnAt = [];
    private readonly List<Note> notes = [];
    private readonly ScaleTransform noteScale = new(1, 1);
    private double uiScale = 1;
    private long downAt;
    private bool barrelDown;
    private bool suppress;
    private enum Tool { Draw, Erase, Move, PlaceNote }
    private Tool tool;
    private int toolVersion;
    private DragGesture? drag;
    private InputDevice? dragDevice;
    private bool busy;
    private bool exported;
    private int agentIndex;
    private bool draftDirty;
    private long revision;

    internal IReadOnlyList<Note> Notes => notes;
    internal bool CloseAfterExport { get; set; } = true;

    internal Editor(BitmapSource image, Handoff handoff, Int32Rect? placement, ReviewSource? review = null,
        AnnotationDraft? draft = null)
    {
        this.image = image;
        this.handoff = handoff;
        this.placement = placement;
        this.review = review;
        this.draft = draft ?? AnnotationDraft.Create();
        draftTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
        draftTimer.Tick += (_, _) => SaveDraft();
        InitializeComponent();
        Screenshot.Source = image;
        ImageLayer.Width = image.PixelWidth;
        ImageLayer.Height = image.PixelHeight;
        Markup.DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = Color.FromRgb(0xFF, 0x3B, 0x30), Width = 4, Height = 4, IgnorePressure = false, FitToCurve = true
        };
        Stylus.SetIsPressAndHoldEnabled(ImageLayer, false);
        Stylus.SetIsFlicksEnabled(ImageLayer, false);
        Markup.Strokes.StrokesChanged += StrokesChanged;
        Markup.PreviewStylusDown += (_, e) =>
        {
            downAt = Stopwatch.GetTimestamp();
            barrelDown = e.StylusDevice.StylusButtons.Any(b =>
                b.Guid == StylusPointProperties.BarrelButton.Id && b.StylusButtonState == StylusButtonState.Down);
        };
        Markup.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.StylusDevice is not null) return;
            downAt = Stopwatch.GetTimestamp();
            barrelDown = false;
        };
        Markup.StrokeCollected += StrokeCollected;
        ImageLayer.PreviewMouseLeftButtonDown += PlaceArmedNote;
        WireDragInput();
        Fit.SizeChanged += (_, _) => UpdateScale();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (tool is Tool.Move or Tool.PlaceNote) SetTool(Tool.Draw);
            else Close();
            e.Handled = true;
        };
        ShowAgent();
        AgentButton.Visibility = handoff.Agents.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (review is not null)
        {
            Title = $"Annotate-to-Agent — {review.Name}";
            SaveButton.Visibility = review.Project is null ? Visibility.Collapsed : Visibility.Visible;
        }
        SourceInitialized += (_, _) =>
        {
            if (placement is not { } bounds) return;
            var hwnd = new WindowInteropHelper(this).Handle;
            // SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED; physical pixels under PerMonitorV2.
            SetWindowPos(hwnd, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0004 | 0x0010 | 0x0020);
        };
        Loaded += (_, _) => { UpdateScale(); Activate(); };
        SetStatus(Hint);
    }

    private const string Hint = "Draw with the pen. Press and hold (or tap ＋ Note) where a note should go. "
        + "Single-click the pen button to dictate into the note.";

    // ---------- ink ----------

    private void SetInk(object sender, RoutedEventArgs e)
    {
        Markup.DefaultDrawingAttributes.Color = ((RadioButton)sender).Background is SolidColorBrush brush
            ? brush.Color : Colors.Red;
        SetTool(Tool.Draw);
    }

    private void ToggleMode(object sender, RoutedEventArgs e) =>
        SetTool(tool == Tool.Erase ? Tool.Draw : Tool.Erase);

    private void SetTool(Tool selected, string? status = null)
    {
        var saved = true;
        if (tool != selected)
        {
            ReleaseDrag();
            saved = SaveDraft();
            toolVersion++;
            tool = selected;
            Markup.EditingMode = selected switch
            {
                Tool.Draw => InkCanvasEditingMode.Ink,
                Tool.Erase => InkCanvasEditingMode.EraseByStroke,
                _ => InkCanvasEditingMode.None
            };
            Markup.EditingModeInverted = selected is Tool.Draw or Tool.Erase
                ? InkCanvasEditingMode.EraseByStroke : InkCanvasEditingMode.None;
            foreach (var note in notes) note.Text.IsHitTestVisible = selected != Tool.Move;
            ModeButton.Content = selected == Tool.Erase ? "Draw" : "Erase";
            if (selected == Tool.Move) HandButton.Background = ToolHighlight;
            else HandButton.ClearValue(BackgroundProperty);
            if (selected == Tool.PlaceNote) NoteButton.Background = ToolHighlight;
            else NoteButton.ClearValue(BackgroundProperty);
            if (selected == Tool.Move) FocusManager.SetFocusedElement(this, this);
        }
        if (saved) SetStatus(status ?? selected switch
        {
            Tool.Move => "Drag a mark or note. Tap Move again or choose a colour to draw.",
            Tool.PlaceNote => "Tap where the note should go.",
            Tool.Erase => "Drag over a mark to erase it.",
            _ => Hint
        });
    }

    private static SolidColorBrush ToolHighlight => new(Color.FromRgb(0x3A, 0x6E, 0xF0));

    private void StrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
    {
        if (suppress) return;
        PushUndo(e.Added.Count == 1 ? e.Added[0] : null, () =>
        {
            Markup.Strokes.Remove(e.Added);
            Markup.Strokes.Add(e.Removed);
            foreach (var stroke in e.Added) pending.Remove(stroke);
        });
        foreach (var stroke in e.Removed) pending.Remove(stroke);
        pending.AddRange(e.Added);
        foreach (var stroke in e.Added) drawnAt[stroke] = Stopwatch.GetTimestamp();
        MarkChanged();
        foreach (var note in notes) UpdateNote(note);
    }

    private void StrokeCollected(object? sender, InkCanvasStrokeCollectedEventArgs e)
    {
        var stroke = e.Stroke;
        var held = Stopwatch.GetElapsedTime(downAt);
        var bounds = stroke.GetBounds();
        var tiny = bounds.Width <= 16 * uiScale && bounds.Height <= 16 * uiScale;
        if (tiny && !barrelDown && held < HoldForNote && !DotsALetter(stroke))
        {
            // A quick tap is neither ink nor a note.
            Discard(stroke);
            return;
        }
        if (!barrelDown && !(tiny && held >= HoldForNote)) return;
        // A press-and-hold or a barrel-button tap places a note instead of ink.
        var point = stroke.StylusPoints[^1].ToPoint();
        Discard(stroke);
        AddNote(point);
    }

    private void Discard(Stroke stroke)
    {
        if (undo.TryPeek(out var top) && top.Added == stroke) undo.Pop();
        suppress = true;
        try { Markup.Strokes.Remove(stroke); }
        finally { suppress = false; }
        pending.Remove(stroke);
        drawnAt.Remove(stroke);
        UndoButton.IsEnabled = undo.Count > 0;
    }

    // Keep a tap that dots an i or ends a sentence: right after other ink and right beside it.
    private bool DotsALetter(Stroke dot)
    {
        var previous = pending.Where(s => s != dot && Markup.Strokes.Contains(s)).LastOrDefault();
        if (previous is null || Stopwatch.GetElapsedTime(Time(previous)) > TimeSpan.FromSeconds(1.5)) return false;
        var near = previous.GetBounds();
        near.Inflate(40 * uiScale, 40 * uiScale);
        return near.IntersectsWith(dot.GetBounds());
    }

    private void Undo(object sender, RoutedEventArgs e)
    {
        ReleaseDrag();
        if (!undo.TryPop(out var change)) return;
        suppress = true;
        try { change.Revert(); }
        finally { suppress = false; }
        UndoButton.IsEnabled = undo.Count > 0;
        foreach (var note in notes) UpdateNote(note);
        MarkChanged();
    }

    private void PushUndo(Stroke? added, Action revert)
    {
        undo.Push((added, revert));
        UndoButton.IsEnabled = true;
    }

    // ---------- notes ----------

    private void ToggleHand(object sender, RoutedEventArgs e) =>
        SetTool(tool == Tool.Move ? Tool.Draw : Tool.Move);

    internal bool HandMode => tool == Tool.Move;

    private void ArmNote(object sender, RoutedEventArgs e) =>
        SetTool(tool == Tool.PlaceNote ? Tool.Draw : Tool.PlaceNote);

    private void PlaceArmedNote(object sender, MouseButtonEventArgs e)
    {
        if (tool != Tool.PlaceNote || FindNote(e.OriginalSource, out _, out _) is not null) return;
        e.Handled = true;
        SetTool(Tool.Draw);
        AddNote(e.GetPosition(ImageLayer));
    }

    // The note belongs to the mark drawn just before it: the last stroke plus the strokes of the
    // same colour drawn right before it, not everything drawn since the previous note.
    private List<Stroke> LastMark()
    {
        var live = pending.Where(Markup.Strokes.Contains).ToList();
        if (live.Count == 0) return [];
        var mark = new List<Stroke> { live[^1] };
        for (var i = live.Count - 2; i >= 0; i--)
        {
            var stroke = live[i];
            if (stroke.DrawingAttributes.Color != mark[0].DrawingAttributes.Color) break;
            var gap = TimeSpan.FromSeconds((double)(Time(mark[0]) - Time(stroke)) / Stopwatch.Frequency);
            if (gap > MarkGap) break;
            mark.Insert(0, stroke);
        }
        return mark;
    }

    private long Time(Stroke stroke) => drawnAt.TryGetValue(stroke, out var at) ? at : 0;

    internal Note AddNote(Point at)
    {
        var strokes = LastMark();
        pending.Clear();
        var color = strokes.LastOrDefault()?.DrawingAttributes.Color ?? Markup.DefaultDrawingAttributes.Color;
        var note = CreateNote(at, strokes, color, "");
        MarkChanged();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (tool != Tool.Move && notes.Contains(note)) note.Text.Focus();
        });
        SetStatus($"Note {notes.Count}: dictate with the pen button, type, or tap ✎ to write.");
        return note;
    }

    private Note CreateNote(Point at, List<Stroke> strokes, Color color, string content)
    {
        var brush = new SolidColorBrush(color);

        var number = new TextBlock { Foreground = Brushes.White, FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var write = SmallButton("✎", "Write by hand");
        var remove = SmallButton("✕", "Delete note");
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Children = { write, remove } };
        var header = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.SizeAll,
            MinHeight = 40, Margin = new Thickness(0, 0, 0, 4), ToolTip = "Drag to move" };
        DockPanel.SetDock(controls, Dock.Right);
        header.Children.Add(controls);
        var numberDisc = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = brush,
            VerticalAlignment = VerticalAlignment.Center, Child = number
        };
        DockPanel.SetDock(numberDisc, Dock.Left);
        header.Children.Add(numberDisc);
        // A wide grip so the pen has an obvious place to grab.
        var grip = new TextBlock
        {
            Text = "⠿⠿⠿", FontSize = 20, Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xAA)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(grip);
        var text = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 48, FontSize = 16,
            Foreground = Brushes.Black, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(2), Text = content
        };
        Stylus.SetIsPressAndHoldEnabled(text, true);
        AutomationProperties_SetName(text, "Note");
        var box = new Border
        {
            Width = 300, Background = new SolidColorBrush(Color.FromArgb(0xF4, 0xFF, 0xFF, 0xFF)),
            BorderBrush = brush, BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8), LayoutTransform = noteScale,
            Child = new StackPanel { Children = { header, text } }
        };
        var badgeNumber = new TextBlock { Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var badge = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = brush,
            BorderBrush = Brushes.White, BorderThickness = new Thickness(2), LayoutTransform = noteScale,
            Child = badgeNumber, IsHitTestVisible = false
        };
        var leader = new Line { Stroke = brush, IsHitTestVisible = false, StrokeDashArray = [3, 2] };

        var note = new Note
        {
            Strokes = strokes, Color = color, Box = box, Text = text, Number = number, Controls = controls, Grip = grip,
            Header = header, Leader = leader, Badge = badge, BadgeNumber = badgeNumber, Position = at
        };
        NotesLayer.Children.Insert(0, leader);
        NotesLayer.Children.Add(badge);
        NotesLayer.Children.Add(box);
        notes.Add(note);

        write.Click += (_, _) => { text.Focus(); TouchKeyboard.Show(new WindowInteropHelper(this).Handle); };
        remove.Click += (_, _) => RemoveNote(note);
        box.SizeChanged += (_, _) => UpdateNote(note);
        text.TextChanged += (_, _) => MarkChanged();
        text.IsHitTestVisible = tool != Tool.Move;
        Renumber();
        UpdateNote(note);
        return note;
    }

    private static Button SmallButton(string label, string tip) => new()
    {
        Content = label, ToolTip = tip, Width = 34, Height = 30, Margin = new Thickness(4, 0, 0, 0),
        Padding = new Thickness(0), Focusable = false, Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xEF, 0xF2)),
        Foreground = Brushes.Black, BorderThickness = new Thickness(0)
    };

    private static void AutomationProperties_SetName(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);

    private sealed record DragGesture(Point Start, Rect Bounds, Action<Vector> Translate, bool IsInk)
    {
        internal Vector Offset { get; set; }
        internal bool StartedMoving { get; set; }
    }

    private Note? FindNote(object source, out bool onHeader, out bool onButton)
    {
        onHeader = onButton = false;
        for (var element = source as DependencyObject; element is not null && element != ImageLayer;
             element = element is Visual visual ? VisualTreeHelper.GetParent(visual)
                 : (element as FrameworkContentElement)?.Parent)
        {
            onButton |= element is Button;
            if (notes.FirstOrDefault(n => n.Header == element) is { } headerNote)
            {
                onHeader = true;
                return headerNote;
            }
            if (notes.FirstOrDefault(n => n.Box == element) is { } boxNote) return boxNote;
        }
        return null;
    }

    internal bool BeginDrag(object source, Point at)
    {
        if (drag is not null || tool == Tool.PlaceNote) return false;
        if (FindNote(source, out var onHeader, out var onButton) is { } note)
        {
            if (onButton || (!onHeader && tool != Tool.Move)) return false;
            var box = note.Box;
            var origin = new Point(Canvas.GetLeft(box), Canvas.GetTop(box));
            var bounds = new Rect(origin, new Size(box.ActualWidth * uiScale, box.ActualHeight * uiScale));
            drag = new DragGesture(at, bounds, delta =>
            {
                note.Position = new Point(Canvas.GetLeft(box), Canvas.GetTop(box)) + delta;
                UpdateNote(note);
            }, IsInk: false);
            return true;
        }
        if (tool != Tool.Move || Markup.Strokes.HitTest(at, 24 * uiScale).LastOrDefault() is not { } hit)
            return false;
        var linked = notes.LastOrDefault(n => n.Strokes.Contains(hit));
        var strokes = new StrokeCollection(linked?.Strokes.Where(Markup.Strokes.Contains) ?? [hit]);
        drag = new DragGesture(at, strokes.GetBounds(), delta =>
        {
            var matrix = Matrix.Identity;
            matrix.Translate(delta.X, delta.Y);
            strokes.Transform(matrix, applyToStylusTip: false);
            foreach (var linkedNote in notes) UpdateNote(linkedNote);
        }, IsInk: true);
        return true;
    }

    internal void DragTo(Point at)
    {
        if (drag is not { } gesture) return;
        var offset = at - gesture.Start;
        if (!gesture.StartedMoving && offset.Length < 3 * uiScale) return;
        gesture.StartedMoving = true;
        var bounds = gesture.Bounds;
        offset.X = Math.Clamp(offset.X, Math.Min(0, -bounds.Left), Math.Max(0, image.PixelWidth - bounds.Right));
        offset.Y = Math.Clamp(offset.Y, Math.Min(0, -bounds.Top), Math.Max(0, image.PixelHeight - bounds.Bottom));
        if (offset == gesture.Offset) return;
        gesture.Translate(offset - gesture.Offset);
        gesture.Offset = offset;
    }

    internal void FinishDrag()
    {
        var gesture = drag;
        drag = null;
        dragDevice = null;
        if (gesture is null || gesture.Offset.LengthSquared == 0) return;
        if (gesture.IsInk) PushUndo(null, () => gesture.Translate(-gesture.Offset));
        MarkChanged();
        if (tool != Tool.Move) return;
        var version = toolVersion;
        // Return to ink after the pen-up and capture-loss events have completed.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (IsLoaded && tool == Tool.Move && toolVersion == version && drag is null)
                SetTool(Tool.Draw, gesture.IsInk ? "Mark moved. Back to drawing." : "Note moved. Back to drawing.");
        });
    }

    private void ReleaseDrag()
    {
        var device = dragDevice;
        FinishDrag();
        if (device is StylusDevice pen && pen.Captured == ImageLayer) pen.Capture(null);
        if (device is MouseDevice mouse && mouse.Captured == ImageLayer) mouse.Capture(null);
    }

    private void WireDragInput()
    {
        ImageLayer.PreviewStylusDown += (_, e) =>
        {
            if (e.Inverted || !BeginDrag(e.OriginalSource, e.GetPosition(ImageLayer))) return;
            e.Handled = true;
            if (e.StylusDevice.Capture(ImageLayer)) dragDevice = e.StylusDevice;
            else FinishDrag();
        };
        ImageLayer.PreviewStylusMove += (_, e) =>
        {
            if (e.StylusDevice != dragDevice) return;
            DragTo(e.GetPosition(ImageLayer));
            e.Handled = true;
        };
        ImageLayer.PreviewStylusUp += (_, e) =>
        {
            if (e.StylusDevice != dragDevice) return;
            DragTo(e.GetPosition(ImageLayer));
            e.Handled = true;
            ReleaseDrag();
        };
        ImageLayer.LostStylusCapture += (_, e) =>
        {
            if (e.StylusDevice == dragDevice && e.StylusDevice.Captured != ImageLayer) FinishDrag();
        };
        ImageLayer.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.StylusDevice is not null || !BeginDrag(e.OriginalSource, e.GetPosition(ImageLayer))) return;
            e.Handled = true;
            if (e.MouseDevice.Capture(ImageLayer)) dragDevice = e.MouseDevice;
            else FinishDrag();
        };
        ImageLayer.PreviewMouseMove += (_, e) =>
        {
            if (e.StylusDevice is not null || e.MouseDevice != dragDevice) return;
            DragTo(e.GetPosition(ImageLayer));
            e.Handled = true;
        };
        ImageLayer.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.StylusDevice is not null || e.MouseDevice != dragDevice) return;
            DragTo(e.GetPosition(ImageLayer));
            e.Handled = true;
            ReleaseDrag();
        };
        ImageLayer.LostMouseCapture += (_, e) =>
        {
            if (e.MouseDevice == dragDevice && e.MouseDevice.Captured != ImageLayer) FinishDrag();
        };
        Deactivated += (_, _) => ReleaseDrag();
    }

    private void RemoveNote(Note note)
    {
        NotesLayer.Children.Remove(note.Box);
        NotesLayer.Children.Remove(note.Badge);
        NotesLayer.Children.Remove(note.Leader);
        notes.Remove(note);
        MarkChanged();
        Renumber();
    }

    private void Renumber()
    {
        for (var i = 0; i < notes.Count; i++)
        {
            notes[i].Number.Text = $"{i + 1}";
            notes[i].BadgeNumber.Text = $"{i + 1}";
        }
    }

    private Rect? MarkBounds(Note note)
    {
        Rect? bounds = null;
        foreach (var stroke in note.Strokes.Where(Markup.Strokes.Contains))
        {
            var b = stroke.GetBounds();
            bounds = bounds is { } r ? Rect.Union(r, b) : b;
        }
        return bounds;
    }

    private void UpdateNote(Note note)
    {
        var width = note.Box.ActualWidth * uiScale;
        var height = note.Box.ActualHeight * uiScale;
        var x = Math.Clamp(note.Position.X, 0, Math.Max(0, image.PixelWidth - width));
        var y = Math.Clamp(note.Position.Y, 0, Math.Max(0, image.PixelHeight - height));
        Canvas.SetLeft(note.Box, x);
        Canvas.SetTop(note.Box, y);

        if (MarkBounds(note) is not { } mark)
        {
            note.Badge.Visibility = Visibility.Collapsed;
            note.Leader.Visibility = Visibility.Collapsed;
            return;
        }
        var badgeSize = 30 * uiScale;
        var anchor = new Point(mark.Right, mark.Top);
        Canvas.SetLeft(note.Badge, anchor.X - badgeSize / 2);
        Canvas.SetTop(note.Badge, anchor.Y - badgeSize / 2);
        note.Badge.Visibility = Visibility.Visible;

        var box = new Rect(x, y, width, height);
        var target = new Point(Math.Clamp(anchor.X, box.Left, box.Right), Math.Clamp(anchor.Y, box.Top, box.Bottom));
        note.Leader.X1 = anchor.X; note.Leader.Y1 = anchor.Y;
        note.Leader.X2 = target.X; note.Leader.Y2 = target.Y;
        note.Leader.StrokeThickness = 3 * uiScale;
        note.Leader.Visibility = box.Contains(anchor) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateScale()
    {
        if (Fit.ActualWidth <= 0 || Fit.ActualHeight <= 0) return;
        var fit = Math.Min(Fit.ActualWidth / image.PixelWidth, Fit.ActualHeight / image.PixelHeight);
        uiScale = 1 / fit;
        noteScale.ScaleX = noteScale.ScaleY = uiScale;
        Markup.DefaultDrawingAttributes.Width = Markup.DefaultDrawingAttributes.Height = 3.5 * uiScale;
        foreach (var note in notes) UpdateNote(note);
    }

    private void MoveToolbar(object sender, RoutedEventArgs e)
    {
        var top = Toolbar.VerticalAlignment == VerticalAlignment.Top;
        Toolbar.VerticalAlignment = top ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        Toolbar.Margin = top ? new Thickness(0, 0, 0, 64) : new Thickness(0, 10, 0, 0);
        StatusPanel.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        StatusPanel.Margin = top ? new Thickness(0, 14, 0, 0) : new Thickness(0, 0, 0, 14);
    }

    // ---------- local recovery ----------

    private void MarkChanged()
    {
        revision++;
        exported = false;
        draftDirty = true;
        if (!draftTimer.IsEnabled) draftTimer.Start();
    }

    private bool SaveDraft()
    {
        draftTimer.Stop();
        if (!draftDirty) return true;
        try
        {
            if (HasMarks)
            {
                var ids = Markup.Strokes.Select((stroke, index) => (stroke, index))
                    .ToDictionary(entry => entry.stroke, entry => entry.index);
                int[] Links(IEnumerable<Stroke> strokes) => strokes.Where(ids.ContainsKey).Select(s => ids[s]).ToArray();
                var source = review is null ? null : new DraftReview(review.Name, review.SourcePath, review.Sha256, review.Project);
                var records = notes.Select(n => new DraftNote(n.Position.X, n.Position.Y, n.Text.Text,
                    n.Color.ToString(), Links(n.Strokes))).ToArray();
                draft.Save(image, Markup.Strokes, new DraftState(source, records, Links(LastMark())));
            }
            else draft.Delete();
            draftDirty = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("Could not save a local draft. Your marks are still open.", true);
            return false;
        }
    }

    internal static Editor Recover(AnnotationDraft draft, Handoff handoff, Int32Rect? placement)
    {
        var (source, strokes, state) = draft.Load();
        var review = state.Review is { } info
            ? new ReviewSource(info.Name, info.SourcePath, info.Sha256, source, info.Project) : null;
        var editor = new Editor(source, handoff, placement, review, draft);
        editor.suppress = true;
        editor.Markup.Strokes.Add(strokes);
        editor.suppress = false;
        List<Stroke> Links(int[] ids) => ids.Select(i => strokes[i]).ToList();
        foreach (var note in state.Notes)
            editor.CreateNote(new Point(note.X, note.Y), Links(note.Strokes),
                (Color)ColorConverter.ConvertFromString(note.Color), note.Text);
        editor.pending.AddRange(Links(state.Pending));
        editor.SetStatus("Draft recovered. Keep drawing or export when ready.");
        return editor;
    }

    private void MarkExported(long savedRevision)
    {
        if (revision != savedRevision) return;
        exported = true;
        draftDirty = false;
        draftTimer.Stop();
        DeleteDraft();
    }

    private void DeleteDraft()
    {
        try { draft.Delete(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("The local recovery draft could not be removed.", true);
        }
    }

    // ---------- export ----------

    internal IReadOnlyList<NoteRecord> NoteRecords() => notes.Select((n, i) =>
    {
        var mark = MarkBounds(n);
        return new NoteRecord(i + 1, n.Text.Text.Trim(), $"#{n.Color.R:X2}{n.Color.G:X2}{n.Color.B:X2}",
            Math.Round(Canvas.GetLeft(n.Box)), Math.Round(Canvas.GetTop(n.Box)),
            mark is { } m ? new NoteMark(Math.Round(m.X), Math.Round(m.Y), Math.Round(m.Width), Math.Round(m.Height)) : null);
    }).ToList();

    internal byte[] RenderPng()
    {
        Keyboard.ClearFocus();
        FocusManager.SetFocusedElement(this, this);
        var hidden = notes.Where(n => n.Text.Text.Trim().Length == 0).ToList();
        foreach (var n in notes) { n.Controls.Visibility = Visibility.Collapsed; n.Grip.Visibility = Visibility.Hidden; }
        foreach (var n in hidden) n.Box.Visibility = n.Leader.Visibility = Visibility.Hidden;
        try
        {
            ImageLayer.UpdateLayout();
            var width = image.PixelWidth;
            var height = image.PixelHeight;
            var area = new Rect(0, 0, width, height);
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
            {
                context.DrawImage(image, area);
                context.DrawRectangle(new VisualBrush(ImageLayer)
                {
                    ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area,
                    ViewportUnits = BrushMappingMode.Absolute, Viewport = area, Stretch = Stretch.Fill
                }, null, area);
            }
            var rendered = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rendered.Render(drawing);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rendered));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
        finally
        {
            foreach (var n in notes) { n.Controls.Visibility = Visibility.Visible; n.Grip.Visibility = Visibility.Visible; }
            foreach (var n in hidden) n.Box.Visibility = Visibility.Visible;
            foreach (var n in notes) UpdateNote(n);
        }
    }

    private bool HasMarks => Markup.Strokes.Count > 0 || notes.Count > 0;

    private void CopyImage(object sender, RoutedEventArgs e)
    {
        if (!HasMarks) { SetStatus("Draw a mark or add a note first.", true); return; }
        try
        {
            ReleaseDrag();
            var savedRevision = revision;
            var bytes = RenderPng();
            ClipboardPng.SetPng(bytes);
            MarkExported(savedRevision);
            SetStatus("Copied. Paste it into any agent.");
            CloseSoon(TimeSpan.FromMilliseconds(700));
        }
        catch (Exception ex) when (ex is COMException or ExternalException or IOException)
        {
            SetStatus("The clipboard was busy. Tap Copy again.", true);
        }
    }

    private string Agent => handoff.Agents[agentIndex % handoff.Agents.Count];

    private void ShowAgent()
    {
        var name = Handoff.Name(Agent);
        AgentButton.Content = name;
        ThreadButton.ToolTip = $"Send to {name} to start a new thread from these notes";
    }

    private void NextAgent(object sender, RoutedEventArgs e)
    {
        agentIndex = (agentIndex + 1) % handoff.Agents.Count;
        ShowAgent();
        SetStatus($"New thread goes to {Handoff.Name(Agent)}.");
    }

    private async void NewThread(object sender, RoutedEventArgs e)
    {
        if (!notes.Any(n => n.Text.Text.Trim().Length > 0))
        {
            SetStatus("Add a note with what you want first — the new thread starts from your notes.", true);
            return;
        }
        await Run(async () =>
        {
            ReleaseDrag();
            var savedRevision = revision;
            var export = Export.Save(review, image, NoteRecords(), RenderPng());
            var agent = Agent;
            Outbox.Enqueue(handoff, export, NoteRecords(), review, agent);
            MarkExported(savedRevision); // saved durably; delivery continues in the background if this attempt cannot finish
            SetStatus($"Sending to {Handoff.Name(agent)}…");
            var (result, message) = await Outbox.TrySend(export.Folder);
            SetStatus(message, result == SendResult.Failed);
            if (result != SendResult.Failed && revision == savedRevision)
                CloseSoon(TimeSpan.FromSeconds(result == SendResult.Sent ? 2.5 : 4));
        });
    }

    private async void SaveReview(object sender, RoutedEventArgs e)
    {
        if (review?.Project is not { } project) return;
        if (!HasMarks) { SetStatus("Draw a mark or add a note first.", true); return; }
        await Run(async () =>
        {
            ReleaseDrag();
            var savedRevision = revision;
            var export = Export.Save(review, image, NoteRecords(), RenderPng());
            SetStatus("Saving review…");
            await project.Deliver(export);
            MarkExported(savedRevision);
            SetStatus($"Saved on {project.Host} and this PC.");
        });
    }

    private void CloseSoon(TimeSpan delay)
    {
        if (!CloseAfterExport) return;
        var savedRevision = revision;
        var timer = new DispatcherTimer { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (revision == savedRevision) Close();
        };
        timer.Start();
    }

    private void CloseEditor(object sender, RoutedEventArgs e) => Close();

    private async Task Run(Func<Task> operation)
    {
        if (busy) return;
        busy = true;
        Toolbar.IsEnabled = false;
        try { await operation(); }
        catch (DeliveryException ex) { SetStatus(ex.Message, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or Win32Exception)
        {
            SetStatus("That did not complete. Check the connection and try again. Your marks are still here.", true);
        }
        finally
        {
            busy = false;
            Toolbar.IsEnabled = true;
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
        ReleaseDrag();
        if (!exported && HasMarks && MessageBox.Show(this, "Discard these marks and notes?", "Annotate-to-Agent",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            e.Cancel = true;
            SaveDraft();
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        draftTimer.Stop();
        try { DeleteDraft(); }
        finally { draft.Dispose(); }
        base.OnClosed(e);
    }

    internal void DiscardForTest() => exported = true;

    [DllImport("user32", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}

internal static class ClipboardPng
{
    internal static void SetPng(byte[] png)
    {
        using var input = new MemoryStream(png);
        var bitmap = BitmapFrame.Create(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var data = new DataObject();
        data.SetData("PNG", new MemoryStream(png), false);
        data.SetImage(bitmap);
        for (var attempt = 0; ; attempt++)
        {
            try { Clipboard.SetDataObject(data, true); return; }
            catch (COMException) when (attempt < 5) { Thread.Sleep(60); }
        }
    }
}

internal static class TouchKeyboard
{
    [ComImport, Guid("37c994e7-432b-4834-a2f7-dce1f13b834b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITipInvocation { void Toggle(IntPtr hwnd); }

    [ComImport, Guid("4ce576fa-83dc-4F88-951c-9d0782b4e376")]
    private class UIHostNoLaunch;

    internal static void Show(IntPtr owner)
    {
        try
        {
            var tip = (ITipInvocation)new UIHostNoLaunch();
            tip.Toggle(GetDesktopWindow());
            Marshal.ReleaseComObject(tip);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            var tabTip = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
                "microsoft shared", "ink", "TabTip.exe");
            if (File.Exists(tabTip))
                try { Process.Start(new ProcessStartInfo(tabTip) { UseShellExecute = true }); }
                catch (Win32Exception) { }
        }
    }

    [DllImport("user32")] private static extern IntPtr GetDesktopWindow();
}
