using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace AnnotateToAgent;

internal sealed record ReviewSource(string Name, string SourcePath, string Sha256,
    BitmapSource Image, ReviewProject? Project)
{
    internal static ReviewSource Open(string path, ReviewProject? project = null)
    {
        var sourcePath = project?.SourcePath ?? Path.GetFullPath(path);
        var bytes = File.ReadAllBytes(path);
        using var stream = new MemoryStream(bytes, writable: false);
        var image = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        image.Freeze();
        return new ReviewSource(Path.GetFileName(sourcePath), sourcePath,
            Convert.ToHexStringLower(SHA256.HashData(bytes)), image, project);
    }
}

/// <summary>A marked PNG plus its notes JSON, saved locally before any delivery.</summary>
internal sealed record Export(string Folder, string Id)
{
    internal string Png => $"{Id}.png";
    internal string Json => $"{Id}.json";

    internal static Export Save(ReviewSource? source, BitmapSource image, IReadOnlyList<NoteRecord> notes, byte[] png)
    {
        var id = Guid.NewGuid().ToString("N");
        var folder = Path.Combine(AppPaths.Root, "exports", id);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, $"{id}.png"), png);
        var metadata = JsonSerializer.Serialize(new
        {
            id,
            kind = source is null ? "screen" : "image-review",
            host = Environment.MachineName,
            savedAt = DateTimeOffset.UtcNow,
            source = source is null ? null : new
            {
                file = source.SourcePath,
                host = source.Project?.Host ?? Environment.MachineName,
                sha256 = source.Sha256
            },
            width = image.PixelWidth,
            height = image.PixelHeight,
            markedImage = $"{id}.png",
            notes = notes.Select(n => new
            {
                number = n.Number, text = n.Text, color = n.Color,
                box = new { x = n.X, y = n.Y }, mark = n.Mark
            })
        }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        File.WriteAllText(Path.Combine(folder, $"{id}.json"), metadata);
        return new Export(folder, id);
    }
}

internal sealed record ReviewProject(string Host, string SourcePath, string ReviewFolder)
{
    internal static ReviewProject Load(string path)
    {
        var project = JsonSerializer.Deserialize<ReviewProject>(File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (project is null || !Ssh.IsHost(project.Host)
            || !Ssh.IsRemotePath(project.SourcePath) || !Ssh.IsRemotePath(project.ReviewFolder))
            throw new DeliveryException("The image review shortcut has an invalid SSH host or path.");
        return project;
    }

    internal async Task<ReviewSource> Fetch()
    {
        var temporary = Directory.CreateTempSubdirectory("annotate-source-");
        try
        {
            await Ssh.Sftp(Host, temporary.FullName, $"get \"{SourcePath}\" source-image\n",
                $"Could not fetch the image from {Host}. Check the connection and open the shortcut again.")
                .ConfigureAwait(false);
            return ReviewSource.Open(Path.Combine(temporary.FullName, "source-image"), this);
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    internal Task Deliver(Export export) => Ssh.Upload(Host, ReviewFolder, export,
        $"Saved on this PC in {export.Folder}. Tap Save review to retry sending to {Host}.");
}

/// <summary>Sends an annotation straight from this PC to T3 Bot (@bot), which decides where the new
/// thread goes. A copy of the marked image is parked on the always-on host so whichever machine the
/// bot picks can open it; if that host is unreachable the notes still go to the bot.</summary>
internal sealed record Handoff(string Host, string Inbox)
{
    internal static Handoff Load()
    {
        var defaults = new Handoff("jiminu", "/home/fabiocolor/.local/share/annotate-to-agent/inbox");
        var path = Path.Combine(AppPaths.Root, "settings.json");
        if (!File.Exists(path)) return defaults;
        try
        {
            var loaded = JsonSerializer.Deserialize<Handoff>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return new Handoff(loaded?.Host ?? defaults.Host, loaded?.Inbox ?? defaults.Inbox);
        }
        catch (Exception ex) when (ex is JsonException or IOException) { return defaults; }
    }

    /// <summary>Returns the status line to show. With dryRun, builds and saves the payload but sends nothing.</summary>
    internal async Task<string> SendToBot(Export export, IReadOnlyList<NoteRecord> notes, ReviewSource? review,
        bool dryRun = false)
    {
        var webhook = Webhook.Load();
        string? image = null;
        if (Ssh.IsHost(Host) && Ssh.IsRemotePath(Inbox))
        {
            try
            {
                await Ssh.Upload(Host, Inbox, export, "image upload failed").ConfigureAwait(false);
                image = $"{Host}:{Inbox}/{export.Png}";
            }
            catch (DeliveryException) { }
        }
        var (title, payload) = BotPayload.Build(export, notes, review, image);
        if (dryRun)
        {
            File.WriteAllText(Path.Combine(export.Folder, "bot-payload.json"), payload);
            return $"Dry run, not sent: {title}" + (image is null ? " (image not uploaded)" : "");
        }
        await webhook.Send(payload).ConfigureAwait(false);
        return image is null
            ? $"Sent to @bot without the image ({Host} unreachable; it is saved on this PC): {title}"
            : $"Sent to @bot: {title}";
    }
}

internal static class BotPayload
{
    internal static (string Title, string Json) Build(Export export, IReadOnlyList<NoteRecord> notes,
        ReviewSource? review, string? image)
    {
        var written = notes.Where(n => n.Text.Trim().Length > 0).ToList();
        var lines = written.Select(n => $"{n.Number}. {n.Text.Trim()}" + (n.Mark is null ? "" : " (points at a numbered mark)"));
        var host = Environment.MachineName;
        var where = image is null
            ? $"The marked image could not be uploaded. It is saved on {host} at `{Path.Combine(export.Folder, export.Png)}`; ask Fabio if you need it."
            : $"Annotated image: `{image}`. Open it first. On {image.Split(':')[0]} it is a local file; from any other machine copy it with `scp {image} .`.";
        var about = review is null
            ? $"It is a screen capture from {host}."
            : $"It is a review of `{review.SourcePath}` on {review.Project?.Host ?? host} (sha256 {review.Sha256[..12]}…).";
        var message = string.Join("\n", new[]
        {
            $"Fabio marked up an image on his Surface ({host}) and wants a new thread from it.", "",
            where + " Each numbered badge on a mark matches the note with that number; red means change this, green means keep this.",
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
            ["note"] = image is null ? "Marked image not uploaded; notes only." : $"Marked image: {image}",
            ["exportId"] = export.Id, ["image"] = image,
            ["sentAt"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")
        });
        return (title, json);
    }
}

/// <summary>The Grok Bot intake webhook from %USERPROFILE%\.config\grokbot\webhook.env, read as data.
/// The URL and Authorization value are never logged or shown.</summary>
internal sealed class Webhook
{
    private readonly Uri url;
    private readonly string authorization;
    private Webhook(Uri url, string authorization) { this.url = url; this.authorization = authorization; }

    internal static string ConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "grokbot", "webhook.env");

    internal static Webhook Load()
    {
        var values = new Dictionary<string, string>();
        if (File.Exists(ConfigPath))
            foreach (var line in File.ReadAllLines(ConfigPath))
            {
                var m = Regex.Match(line, @"^\s*(?:export\s+)?(GROKBOT_WEBHOOK_(?:URL|AUTH))\s*=\s*(.*?)\s*$");
                if (!m.Success) continue;
                var v = m.Groups[2].Value;
                if (v.Length >= 2 && v[0] == v[^1] && v[0] is '"' or '\'') v = v[1..^1];
                values[m.Groups[1].Value] = v;
            }
        values.TryGetValue("GROKBOT_WEBHOOK_URL", out var address);
        values.TryGetValue("GROKBOT_WEBHOOK_AUTH", out var auth);
        if (address is null || !Regex.IsMatch(address, @"\Ahttps://[^\s\p{Cc}]+\z")
            || !Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || string.IsNullOrEmpty(auth) || auth.StartsWith("PASTE_", StringComparison.Ordinal) || Regex.IsMatch(auth, @"\p{Cc}"))
            throw new DeliveryException($"@bot is not set up on this PC: {ConfigPath} is missing or invalid.");
        return new Webhook(uri, auth);
    }

    internal async Task Send(string json)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        HttpResponseMessage response;
        try { response = await http.SendAsync(request).ConfigureAwait(false); }
        catch (TaskCanceledException)
        {
            throw new DeliveryException("No answer from @bot in 20 s. It may still arrive, so check the bot chat before sending again.");
        }
        catch (HttpRequestException)
        {
            throw new DeliveryException("Could not reach @bot (no internet?). Saved on this PC; tap New thread to retry.");
        }
        using (response)
            if (!response.IsSuccessStatusCode)
                throw new DeliveryException($"@bot refused the hand-off (HTTP {(int)response.StatusCode}). Saved on this PC.");
    }
}

internal static class Ssh
{
    internal static bool IsHost(string? host) => Regex.IsMatch(host ?? "", @"\A[a-zA-Z0-9][a-zA-Z0-9.-]*\z");

    internal static bool IsRemotePath(string? path) => path is not null
        && Regex.IsMatch(path, @"\A/(?:[a-zA-Z0-9_. -]+/)*[a-zA-Z0-9_. -]+\z");

    internal static Task Upload(string host, string folder, Export export, string failure) =>
        // Publish the JSON last. Its presence means the corresponding PNG upload completed.
        Sftp(host, export.Folder, $"""
            -mkdir "{folder}"
            cd "{folder}"
            put {export.Png} .{export.Png}.partial
            put {export.Json} .{export.Json}.partial
            rename .{export.Png}.partial {export.Png}
            rename .{export.Json}.partial {export.Json}

            """, failure);

    internal static async Task Sftp(string host, string folder, string commands, string failure) =>
        await Execute("sftp.exe", ["-b", "-", host], folder, commands, failure).ConfigureAwait(false);

    internal static Task<string> Run(string host, string command, string failure) =>
        Execute("ssh.exe", ["-T", host, command], null, "", failure);

    private static async Task<string> Execute(string tool, string[] arguments, string? folder, string input,
        string failure)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "OpenSSH", tool))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder ?? Path.GetTempPath(),
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var option in new[] { "-oBatchMode=yes", "-oStrictHostKeyChecking=yes", "-oConnectTimeout=8" })
            start.ArgumentList.Add(option);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start) ?? throw new DeliveryException(failure);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                process.StandardInput.NewLine = "\n";
                await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token).ConfigureAwait(false);
                process.StandardInput.Close();
                await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
                if (process.ExitCode != 0) throw new DeliveryException(failure);
                return await output.ConfigureAwait(false);
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            throw new DeliveryException(failure);
        }
    }
}
