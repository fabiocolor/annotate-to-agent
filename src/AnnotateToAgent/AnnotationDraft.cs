using System.IO.Compression;
using System.Text.Json;
using System.Windows.Ink;
using System.Windows.Media.Imaging;

namespace AnnotateToAgent;

internal sealed record DraftNote(double X, double Y, string Text, string Color, int[] Strokes);
internal sealed record DraftReview(string Name, string SourcePath, string Sha256, ReviewProject? Project)
{
    internal bool Matches(ReviewSource source) =>
        SourcePath == source.SourcePath && Sha256 == source.Sha256 && Project == source.Project;
}
internal sealed record DraftState(DraftReview? Review, DraftNote[] Notes, int[] Pending);

internal sealed class AnnotationDraft(string folder) : IDisposable
{
    private FileStream? lease;
    private static string Root => Path.Combine(AppPaths.Root, "drafts");
    private string StatePath => Path.Combine(folder, "state.zip");
    private string ImagePath => Path.Combine(folder, "source.png");

    internal static AnnotationDraft Create() => new(Path.Combine(Root, Guid.NewGuid().ToString("N")));

    internal static AnnotationDraft? Latest(ReviewSource? review)
    {
        if (!Directory.Exists(Root)) return null;
        foreach (var path in Directory.EnumerateDirectories(Root)
                     .Where(path => File.Exists(Path.Combine(path, "state.zip")))
                     .OrderByDescending(path => File.GetLastWriteTimeUtc(Path.Combine(path, "state.zip"))))
        {
            var draft = new AnnotationDraft(path);
            try
            {
                draft.Acquire();
                if (review is null && File.Exists(draft.StatePath)) return draft;
                using var archive = ZipFile.OpenRead(draft.StatePath);
                if (review is not null && ReadState(archive).Review?.Matches(review) == true) return draft;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            {
                // Another editor may have removed its draft. Continue looking for this review.
            }
            draft.Dispose();
        }
        return null;
    }

    internal void Save(BitmapSource image, StrokeCollection strokes, DraftState state)
    {
        Directory.CreateDirectory(folder);
        Acquire();
        if (!File.Exists(ImagePath))
        {
            WriteAtomically(ImagePath, stream =>
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                encoder.Save(stream);
            });
        }
        WriteAtomically(StatePath, stream =>
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            using (var ink = archive.CreateEntry("ink.isf").Open()) strokes.Save(ink);
            using (var metadata = archive.CreateEntry("notes.json").Open()) JsonSerializer.Serialize(metadata, state);
        });
    }

    internal (BitmapSource Image, StrokeCollection Strokes, DraftState State) Load()
    {
        using var archive = ZipFile.OpenRead(StatePath);
        using var ink = (archive.GetEntry("ink.isf") ?? throw new InvalidDataException("Missing draft ink.")).Open();
        using var inkData = new MemoryStream();
        ink.CopyTo(inkData);
        inkData.Position = 0;
        using var imageStream = File.OpenRead(ImagePath);
        var image = BitmapFrame.Create(imageStream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        image.Freeze();
        return (image, new StrokeCollection(inkData), ReadState(archive));
    }

    private static DraftState ReadState(ZipArchive archive)
    {
        using var metadata = (archive.GetEntry("notes.json") ?? throw new InvalidDataException("Missing draft notes.")).Open();
        return JsonSerializer.Deserialize<DraftState>(metadata) ?? throw new InvalidDataException("Empty draft.");
    }

    private static void WriteAtomically(string path, Action<Stream> write)
    {
        var temporary = path + ".partial";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            write(stream);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    internal void Delete()
    {
        if (!Directory.Exists(folder)) return;
        Acquire();
        File.Delete(StatePath);
        Dispose();
        Directory.Delete(folder, recursive: true);
    }

    private void Acquire() =>
        lease ??= new FileStream(Path.Combine(folder, "editor.lock"), FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None);

    public void Dispose()
    {
        lease?.Dispose();
        lease = null;
    }
}
