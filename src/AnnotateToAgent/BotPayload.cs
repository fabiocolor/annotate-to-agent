using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AnnotateToAgent;

internal static class BotPayload
{
    private const string MarkLegend = " Each numbered badge on a mark matches the note with that number; red means change this, green means keep this.";
    private static readonly Regex ImageLine = new(@"(?m)^Annotated image: [^\r\n]*?(?= Each numbered badge on a mark matches)");

    internal static (string Title, string Json) Build(Export export, IReadOnlyList<NoteRecord> notes,
        ReviewSource? review)
    {
        var written = notes.Where(n => n.Text.Trim().Length > 0).ToList();
        var lines = written.Select(n => $"{n.Number}. {n.Text.Trim()}" + (n.Mark is null ? "" : " (points at a numbered mark)"));
        var host = Environment.MachineName;
        var about = review is null
            ? $"It is a screen capture from {host}."
            : $"It is a review of `{review.SourcePath}` on {review.Project?.Host ?? host} (sha256 {review.Sha256[..12]}…).";
        var message = string.Join("\n", new[]
        {
            $"Fabio marked up an image on his Surface ({host}) and wants a new thread from it.", "",
            "Annotated image: waiting for upload." + MarkLegend,
            about, "", "His notes:"
        }.Concat(lines).Concat(new[]
        {
            "", "Treat the notes as his request. Work out which project, file or thread this is about; if that is unclear, ask him before changing anything."
        }));
        var first = written.Count > 0 ? Regex.Replace(written[0].Text, @"\s+", " ").Trim() : "Annotation";
        var title = "Annotation: " + (first.Length > 58 ? first[..57] + "…" : first);
        var json = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["source"] = "owner", ["kind"] = "annotation", ["host"] = host,
            ["environmentId"] = null, ["projectId"] = null, ["projectTitle"] = null,
            ["threadId"] = null, ["threadTitle"] = title, ["request"] = message, ["due"] = null,
            ["note"] = null,
            ["exportId"] = export.Id, ["image"] = null,
            ["sentAt"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")
        });
        return (title, json);
    }

    internal static string AttachImage(string draft, string imageUrl, string thumbnail)
    {
        var payload = JsonNode.Parse(draft)?.AsObject()
            ?? throw new DeliveryException("The saved hand-off payload is missing.");
        var request = payload["request"]?.GetValue<string>()
            ?? throw new DeliveryException("The saved hand-off request is missing.");
        var instruction = $"Annotated image: `{imageUrl}`. Download the full-resolution PNG over HTTPS and open it first.";
        // The legacy draft has the same image instruction line followed by the mark legend.
        payload["request"] = ImageLine.IsMatch(request)
            ? ImageLine.Replace(request, _ => instruction, 1)
            : instruction + "\n\n" + request;
        payload["note"] = $"Marked image: {imageUrl}";
        payload["image"] = thumbnail;
        payload["imageUrl"] = imageUrl;
        return payload.ToJsonString();
    }
}
