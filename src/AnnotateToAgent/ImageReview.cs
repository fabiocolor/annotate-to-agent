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

internal sealed record ReviewExport(string Folder, string Id)
{
    internal static ReviewExport Save(ReviewSource source, string notes, Action<Stream> encode)
    {
        var id = Guid.NewGuid().ToString("N");
        var folder = Path.Combine(AppPaths.Root, "reviews", id);
        Directory.CreateDirectory(folder);

        var imageName = $"{id}.png";
        using (var stream = File.Create(Path.Combine(folder, imageName)))
            encode(stream);

        var metadata = JsonSerializer.Serialize(new
        {
            id,
            sourceFile = source.SourcePath,
            sourceHost = source.Project?.Host ?? Environment.MachineName,
            sourceSha256 = source.Sha256,
            width = source.Image.PixelWidth,
            height = source.Image.PixelHeight,
            savedAt = DateTimeOffset.UtcNow,
            notes,
            markedImage = imageName
        }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(folder, $"{id}.json"), metadata);
        return new ReviewExport(folder, id);
    }
}

internal sealed record ReviewProject(string Host, string SourcePath, string ReviewFolder)
{
    internal static ReviewProject Load(string path)
    {
        var project = JsonSerializer.Deserialize<ReviewProject>(File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (project is null || !Regex.IsMatch(project.Host ?? "", @"\A[a-zA-Z0-9][a-zA-Z0-9.-]*\z")
            || !IsRemotePath(project.SourcePath) || !IsRemotePath(project.ReviewFolder))
            throw new DeliveryException("The image review shortcut has an invalid SSH host or path.");
        return project;
    }

    private static bool IsRemotePath(string? path) => path is not null
        && Regex.IsMatch(path, @"\A/(?:[a-zA-Z0-9_. -]+/)*[a-zA-Z0-9_. -]+\z");

    internal async Task<ReviewSource> Fetch()
    {
        var temporary = Directory.CreateTempSubdirectory("annotate-source-");
        try
        {
            await Transfer(temporary.FullName, $"get \"{SourcePath}\" source-image\n",
                $"Could not fetch the image from {Host}. Check the connection and open the shortcut again.")
                .ConfigureAwait(false);
            return ReviewSource.Open(Path.Combine(temporary.FullName, "source-image"), this);
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    internal Task Deliver(ReviewExport export)
    {
        var png = $"{export.Id}.png";
        var json = $"{export.Id}.json";
        // Publish the JSON last. Its presence means the corresponding PNG upload completed.
        var commands = $"""
            cd "{ReviewFolder}"
            put {png} .{png}.partial
            put {json} .{json}.partial
            rename .{png}.partial {png}
            rename .{json}.partial {json}

            """;
        return Transfer(export.Folder, commands,
            $"Saved on this PC in {export.Folder}. Tap Save review to retry sending to {Host}.");
    }

    private async Task Transfer(string folder, string commands, string failureMessage)
    {
        var executable = Path.Combine(Environment.SystemDirectory, "OpenSSH", "sftp.exe");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var option in new[] { "-b", "-", "-oBatchMode=yes", "-oStrictHostKeyChecking=yes",
                     "-oConnectTimeout=8", Host })
            start.ArgumentList.Add(option);

        try
        {
            using var process = Process.Start(start) ?? throw new DeliveryException(failureMessage);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                process.StandardInput.NewLine = "\n";
                await process.StandardInput.WriteAsync(commands.AsMemory(), timeout.Token).ConfigureAwait(false);
                process.StandardInput.Close();
                await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
                if (process.ExitCode != 0) throw new DeliveryException(failureMessage);
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            throw new DeliveryException(failureMessage);
        }
    }
}
