using System.Text.Json;

namespace AnnotateToAgent;

internal enum SendResult { Sent, Queued }

/// <summary>
/// Keep the export on this PC until both the HTTPS upload and webhook post succeed.
/// Once ready, the payload is saved before posting so every retry can reuse it byte for byte.
/// </summary>
internal static class Outbox
{
    private const int CurrentPayloadVersion = 1;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    internal sealed record Entry(string Id, string Title, string Payload, string Stage, int Attempts,
        string? LastError, DateTimeOffset CreatedAt, DateTimeOffset? SentAt, int PayloadVersion = 0);

    private static string PathOf(string folder) => Path.Combine(folder, "outbox.json");

    internal static Entry Enqueue(Export export, IReadOnlyList<NoteRecord> notes, ReviewSource? review)
    {
        var (title, payload) = BotPayload.Build(export, notes, review);
        var entry = new Entry(export.Id, title, payload, "queued", 0, null, DateTimeOffset.UtcNow, null);
        Save(export.Folder, entry);
        return entry;
    }

    internal static Entry? Read(string folder)
    {
        try { return JsonSerializer.Deserialize<Entry>(File.ReadAllText(PathOf(folder))); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static void Save(string folder, Entry entry)
    {
        var temporary = PathOf(folder) + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(entry, Json));
        File.Move(temporary, PathOf(folder), overwrite: true);
    }

    internal static Task<(SendResult Result, string Message)> TrySend(string folder) =>
        TrySend(folder, DriveImageStore.Upload, AnnotationThumbnail.Create, json => Webhook.Load().Send(json));

    internal static async Task<(SendResult Result, string Message)> TrySend(string folder,
        Func<Export, Task<string>> upload, Func<Export, string> thumbnail, Func<string, Task> post)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // The tray and a standalone review window may run in different processes.
            using var claim = Claim(folder);
            if (claim is null) return (SendResult.Queued, "Saved. This annotation is already being sent.");
            var entry = Read(folder) ?? throw new DeliveryException("This annotation's outbox record is missing.");
            if (entry.Stage == "sent") return (SendResult.Sent, $"Sent to @bot: {entry.Title}");
            try
            {
                // Old queued, uploaded and refused entries still have their full PNG next to the outbox.
                if (entry.PayloadVersion != CurrentPayloadVersion)
                {
                    var export = new Export(folder, entry.Id);
                    var preview = thumbnail(export);
                    var url = await upload(export).ConfigureAwait(false);
                    entry = entry with
                    {
                        Stage = "uploaded", PayloadVersion = CurrentPayloadVersion, LastError = null,
                        Payload = BotPayload.AttachImage(entry.Payload, url, preview)
                    };
                    Save(folder, entry);
                }
                await post(entry.Payload).ConfigureAwait(false);
                Save(folder, entry with { Stage = "sent", LastError = null, SentAt = DateTimeOffset.UtcNow });
                return (SendResult.Sent, $"Sent to @bot: {entry.Title}");
            }
            catch (DeliveryException ex)
            {
                Save(folder, entry with { Attempts = entry.Attempts + 1, LastError = ex.Message });
                return (SendResult.Queued, $"Saved. {ex.Message} It will go to @bot by itself later: {entry.Title}");
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException or
                UnauthorizedAccessException or NotSupportedException or System.Runtime.InteropServices.COMException)
            {
                const string message = "Could not prepare or save the annotation for delivery. It will be retried.";
                Save(folder, entry with { Attempts = entry.Attempts + 1, LastError = message });
                return (SendResult.Queued, message);
            }
        }
        finally { Gate.Release(); }
    }

    private static FileStream? Claim(string folder)
    {
        try { return new FileStream(Path.Combine(folder, "outbox.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }

    private static bool IsPending(Entry? entry) => entry is { Stage: "queued" or "uploaded" or "failed" };

    internal static async Task<int> SendPending()
    {
        var root = Path.Combine(AppPaths.Root, "exports");
        if (!Directory.Exists(root)) return 0;
        var waiting = Directory.EnumerateDirectories(root)
            .Select(folder => (folder, entry: Read(folder)))
            .Where(x => IsPending(x.entry))
            .OrderBy(x => x.entry!.CreatedAt).ToList();
        var sent = 0;
        foreach (var (folder, _) in waiting)
        {
            var (result, _) = await TrySend(folder).ConfigureAwait(false);
            if (result == SendResult.Sent) sent++;
        }
        return sent;
    }

    internal static int PendingCount()
    {
        var root = Path.Combine(AppPaths.Root, "exports");
        return Directory.Exists(root)
            ? Directory.EnumerateDirectories(root).Count(folder => IsPending(Read(folder))) : 0;
    }
}
