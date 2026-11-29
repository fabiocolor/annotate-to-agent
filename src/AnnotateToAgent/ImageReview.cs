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

/// <summary>Starts a new T3 thread on the agent host from an export.</summary>
internal sealed record Handoff(string Host, string Inbox, string Command, string Project)
{
    internal static Handoff Load()
    {
        var defaults = new Handoff("jiminu", "/home/fabiocolor/.local/share/annotate-to-agent/inbox",
            "/home/fabiocolor/.local/bin/annotate-new-thread", "/home/fabiocolor/OBSIDIAN");
        var path = Path.Combine(AppPaths.Root, "settings.json");
        if (!File.Exists(path)) return defaults;
        try
        {
            var loaded = JsonSerializer.Deserialize<Handoff>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return new Handoff(loaded?.Host ?? defaults.Host, loaded?.Inbox ?? defaults.Inbox,
                loaded?.Command ?? defaults.Command, loaded?.Project ?? defaults.Project);
        }
        catch (Exception ex) when (ex is JsonException or IOException) { return defaults; }
    }

    internal async Task<string> StartThread(Export export)
    {
        if (!Ssh.IsHost(Host) || !Ssh.IsRemotePath(Inbox) || !Ssh.IsRemotePath(Command) || !Ssh.IsRemotePath(Project))
            throw new DeliveryException("The new-thread settings have an invalid host or path.");
        await Ssh.Upload(Host, Inbox, export,
            $"Saved on this PC in {export.Folder}, but it could not reach {Host}. Tap New thread to retry.");
        var output = await Ssh.Run(Host, $"'{Command}' '{export.Id}' '{Project}'",
            $"The image reached {Host}, but the thread did not start. Tap New thread to retry.");
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var title = lines.FirstOrDefault(l => l.StartsWith("title: ", StringComparison.Ordinal))?[7..] ?? "new thread";
        var viaBot = lines.Any(l => l.StartsWith("thread: ", StringComparison.Ordinal) && l.Contains("@bot"));
        return viaBot ? $"Sent to @bot, which starts the thread: {title}" : $"Thread started on {Host}: {title}";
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
