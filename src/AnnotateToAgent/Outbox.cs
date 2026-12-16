using System.Text.Json;

namespace AnnotateToAgent;

internal enum SendResult { Sent, Queued, Failed }

/// <summary>
/// Durable hand-off queue. New thread saves the export and an outbox.json beside it, then delivers in
/// two steps: park the image on the image host, then hand it to the chosen agent: a post to @bot, or
/// for Dots, Duet and Muse the inbox command on the image host. No agent is ever sent a hand-off whose
/// image is not in place. Anything that cannot finish waits on this PC and the
/// resident app retries it on start, every few minutes, on resume and when the network returns.
/// The payload is built once, so every retry is byte-identical and the exportId dedupe holds.
/// </summary>
internal static class Outbox
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    internal sealed record Entry(string Id, string Host, string Inbox, string Title, string Payload,
        string Stage, int Attempts, string? LastError, DateTimeOffset CreatedAt, DateTimeOffset? SentAt,
        string? Agent = null, string? InboxCommand = null)
    {
        /// <summary>Entries saved before agents could be chosen went to @bot.</summary>
        internal string To => Handoff.Name(Agent);
    }

    private static string PathOf(string folder) => Path.Combine(folder, "outbox.json");

    internal static Entry Enqueue(Handoff handoff, Export export, IReadOnlyList<NoteRecord> notes, ReviewSource? review,
        string agent = "bot")
    {
        if (!Handoff.IsAgent(agent)) throw new DeliveryException($"Unknown agent {agent}.");
        var (title, payload) = BotPayload.Build(export, notes, review, handoff.ImageLocation(export));
        var entry = new Entry(export.Id, handoff.Host, handoff.Inbox, title, payload, "queued", 0, null,
            DateTimeOffset.UtcNow, null, agent, agent == "bot" ? null : handoff.InboxCommand);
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

    /// <summary>Moves one export as far as it can go. With dryRun the image is parked but nothing is posted.</summary>
    internal static async Task<(SendResult Result, string Message)> TrySend(string folder, bool dryRun = false)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try { return await Advance(folder, dryRun).ConfigureAwait(false); }
        finally { Gate.Release(); }
    }

    private static async Task<(SendResult, string)> Advance(string folder, bool dryRun)
    {
        var entry = Read(folder) ?? throw new DeliveryException("This annotation's outbox record is missing.");
        var to = entry.To;
        if (entry.Stage == "sent") return (SendResult.Sent, $"Sent to {to}: {entry.Title}");
        if (entry.Stage == "failed") return (SendResult.Failed, entry.LastError ?? $"{to} refused it.");
        if (entry.Stage == "queued")
        {
            try
            {
                if (!Ssh.IsHost(entry.Host) || !Ssh.IsRemotePath(entry.Inbox))
                    throw new DeliveryException("The image host settings are invalid.");
                await Ssh.Upload(entry.Host, entry.Inbox, new Export(folder, entry.Id),
                    $"{entry.Host} is not reachable").ConfigureAwait(false);
                entry = entry with { Stage = "uploaded", LastError = null };
                Save(folder, entry);
            }
            catch (DeliveryException ex)
            {
                Save(folder, entry with { Attempts = entry.Attempts + 1, LastError = ex.Message });
                return (SendResult.Queued,
                    $"Saved. {ex.Message}, so it will go to {to} by itself once it is: {entry.Title}");
            }
        }
        if (dryRun)
        {
            File.WriteAllText(Path.Combine(folder, "bot-payload.json"), entry.Payload);
            return (SendResult.Queued, $"Dry run: image parked, not sent to {to}: {entry.Title}");
        }
        try
        {
            await Deliver(entry).ConfigureAwait(false);
            Save(folder, entry with { Stage = "sent", LastError = null, SentAt = DateTimeOffset.UtcNow });
            return (SendResult.Sent, $"Sent to {to}: {entry.Title}");
        }
        catch (DeliveryException ex) when (ex.Refused)
        {
            Save(folder, entry with { Stage = "failed", Attempts = entry.Attempts + 1, LastError = ex.Message });
            return (SendResult.Failed, ex.Message);
        }
        catch (DeliveryException ex)
        {
            Save(folder, entry with { Attempts = entry.Attempts + 1, LastError = ex.Message });
            return (SendResult.Queued, $"Saved. {ex.Message} It will go to {to} by itself later: {entry.Title}");
        }
    }

    private static async Task Deliver(Entry entry)
    {
        if (entry.Agent is null or "bot")
        {
            await Webhook.Load().Send(entry.Payload).ConfigureAwait(false);
            return;
        }
        if (!Handoff.IsAgent(entry.Agent) || !Handoff.IsCommand(entry.InboxCommand) || !Ssh.IsHost(entry.Host))
            throw new DeliveryException($"The {entry.To} settings for this annotation are invalid.", refused: true);
        // The inbox command starts one T3 Code workflow run keyed by exportId, so a resend is harmless.
        await Ssh.Run(entry.Host, $"{entry.InboxCommand} {entry.Agent}", entry.Payload,
            $"{entry.Host} did not take the hand-off for {entry.To}.").ConfigureAwait(false);
    }

    /// <summary>Retries every waiting export, oldest first. Returns how many were sent and how many were refused.</summary>
    internal static async Task<(int Sent, int Failed)> SendPending()
    {
        var root = Path.Combine(AppPaths.Root, "exports");
        if (!Directory.Exists(root)) return (0, 0);
        var waiting = Directory.EnumerateDirectories(root)
            .Select(folder => (folder, entry: Read(folder)))
            .Where(x => x.entry is { Stage: "queued" or "uploaded" })
            .OrderBy(x => x.entry!.CreatedAt).ToList();
        int sent = 0, failed = 0;
        foreach (var (folder, _) in waiting)
        {
            var (result, _) = await TrySend(folder).ConfigureAwait(false);
            if (result == SendResult.Sent) sent++;
            else if (result == SendResult.Failed) failed++;
            else break; // still offline: try the rest next time
        }
        return (sent, failed);
    }

    internal static int PendingCount()
    {
        var root = Path.Combine(AppPaths.Root, "exports");
        return Directory.Exists(root)
            ? Directory.EnumerateDirectories(root).Count(f => Read(f) is { Stage: "queued" or "uploaded" }) : 0;
    }
}
