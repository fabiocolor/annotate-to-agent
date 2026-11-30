using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AnnotateToAgent;

internal static class DriveImageStore
{
    private const string Folder = "annotate-drive:Annotate-to-Agent";

    internal static async Task<string> Upload(Export export)
    {
        if (!Guid.TryParseExact(export.Id, "N", out _))
            throw new DeliveryException("The saved annotation has an invalid export ID.");

        var png = Path.Combine(export.Folder, export.Png);
        var destination = $"{Folder}/{export.Png}";
        await Run("copyto", png, destination, "--checksum", "--immutable").ConfigureAwait(false);
        var link = await Run("link", destination).ConfigureAwait(false);
        var url = DownloadUrl(link);
        await VerifyDownload(url, png).ConfigureAwait(false);
        return url;
    }

    internal static string DownloadUrl(string sharingLink)
    {
        // rclone's Google Drive link is a viewer URL. The download must return the PNG itself.
        var match = Regex.Match(sharingLink.Trim(),
            @"\Ahttps://drive\.google\.com/open\?id=([A-Za-z0-9_-]+)(?:&resourcekey=([A-Za-z0-9_-]+))?\z");
        if (!match.Success)
            throw new DeliveryException("Google Drive did not return a supported share link.");
        var url = $"https://drive.usercontent.google.com/download?id={match.Groups[1].Value}&export=download&confirm=t";
        return match.Groups[2].Success ? $"{url}&resourcekey={match.Groups[2].Value}" : url;
    }

    internal static async Task VerifyDownload(string url, string png)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            using var http = new HttpClient(new HttpClientHandler { UseCookies = false });
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            using var local = File.OpenRead(png);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is long length && length != local.Length)
                throw new DeliveryException("The link-shared Drive PNG is not downloadable yet.");
            await using var download = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var expected = await SHA256.HashDataAsync(local, timeout.Token).ConfigureAwait(false);
            var actual = await SHA256.HashDataAsync(download, timeout.Token).ConfigureAwait(false);
            if (!actual.SequenceEqual(expected))
                throw new DeliveryException("The Drive download does not match the saved PNG.");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            throw new DeliveryException("Could not verify the anonymous HTTPS download from Google Drive.");
        }
    }

    private static async Task<string> Run(string command, params string[] arguments)
    {
        var executable = OperatingSystem.IsWindows() ? "rclone.exe" : "rclone";
        var bundled = Path.Combine(AppPaths.Root, executable);
        var start = new ProcessStartInfo(File.Exists(bundled) ? bundled : executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments.Prepend(command).Concat(["--retries", "1"]))
            start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start) ?? throw new DeliveryException("Could not start rclone.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
                if (process.ExitCode != 0)
                    throw new DeliveryException("Google Drive upload or link sharing failed. Check the annotate-drive rclone remote.");
                return await output.ConfigureAwait(false);
            }
            finally
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
        }
        catch (Win32Exception)
        {
            throw new DeliveryException("rclone is required to send annotations to Google Drive.");
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            throw new DeliveryException("Google Drive did not finish the upload or link sharing.");
        }
    }
}
