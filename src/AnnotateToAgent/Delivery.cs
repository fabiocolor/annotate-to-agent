using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace AnnotateToAgent;

internal static class AppPaths
{
    internal static string Root => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "AnnotateToAgent");
    internal static string Images => Path.Combine(Root, "annotations");

    internal static Uri LocalT3()
    {
        var home = Environment.GetEnvironmentVariable("T3CODE_HOME");
        home ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".t3");
        try
        {
            using var runtime = JsonDocument.Parse(File.ReadAllText(Path.Combine(home, "userdata", "server-runtime.json")));
            var port = runtime.RootElement.GetProperty("port").GetInt32();
            if (port is > 0 and <= 65535) return new Uri($"http://127.0.0.1:{port}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or KeyNotFoundException or InvalidOperationException) { }
        return new Uri("http://127.0.0.1:3773");
    }
}

internal sealed class DeliveryException(string message) : Exception(message);

internal sealed record Draft(string Path, Guid Id, DateTimeOffset CreatedAt)
{
    public DateTimeOffset ExpiresAt => CreatedAt.AddHours(24);
}
internal sealed record DestinationThread(string Id, string Title, string Project)
{
    public override string ToString() => $"{Title}  ·  {Project}";
}
internal sealed record ImageLocator(string Kind, string Path, string MimeType, long SizeBytes, DateTimeOffset ExpiresAt);
internal sealed record AnnotationPayload(string Source, string Kind, string Host, string EnvironmentId,
    string Request, Guid AnnotationId, DateTimeOffset SentAt, ImageLocator Image);

internal sealed class AnnotationStore(string folder)
{
    internal Draft Save(Action<Stream> encode)
    {
        Directory.CreateDirectory(folder);
        var id = Guid.NewGuid();
        var path = Path.Combine(folder, $"{id:N}.png");
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            encode(stream);
            return new Draft(path, id, DateTimeOffset.UtcNow);
        }
        catch
        {
            Delete(path);
            throw;
        }
    }

    internal void Sweep()
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var path in Directory.EnumerateFiles(folder, "*.png"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _)
                    && File.GetLastWriteTimeUtc(path) <= DateTime.UtcNow.AddHours(-24))
                    Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

internal sealed class Webhook(HttpClient http, TimeSpan timeout)
{
    internal async Task Send(Uri url, string authorization, AnnotationPayload payload)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload)
        };
        if (!request.Headers.TryAddWithoutValidation("Authorization", authorization))
            throw new DeliveryException("The webhook authorization value is invalid.");
        request.Headers.UserAgent.ParseAdd("Annotate-to-Agent/1.0 (grokbot-ping-compatible)");

        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation.Token);
            if (!response.IsSuccessStatusCode)
                throw new DeliveryException($"The webhook returned HTTP {(int)response.StatusCode}. The annotation is available for retry.");
        }
        catch (OperationCanceledException)
        {
            throw new DeliveryException("The webhook timed out. It may have accepted the annotation. A retry uses the same annotation ID.");
        }
        catch (HttpRequestException)
        {
            throw new DeliveryException("The webhook could not be reached. The annotation is available for retry.");
        }
    }
}

internal static class SecretStore
{
    internal static async Task<string> Get(string key)
    {
        var configured = Environment.GetEnvironmentVariable("ANNOTATE_SECRET_EXE");
        var executable = configured ?? Find();
        if (executable is null || !Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new DeliveryException("The SOPS/age secret command was not found. Set ANNOTATE_SECRET_EXE or add secret to PATH.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (Path.GetExtension(executable).Equals(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            if (executable.IndexOfAny(['%', '!', '"', '\r', '\n']) >= 0)
                throw new DeliveryException("The configured secret command path is invalid.");
            start.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            start.Arguments = $"/d /v:off /s /c \"\"{executable}\" get {key}\"";
        }
        else
        {
            if (!Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                throw new DeliveryException("Configure secret.exe or a secret.cmd wrapper.");
            start.ArgumentList.Add("get");
            start.ArgumentList.Add(key);
        }
        try
        {
            using var process = Process.Start(start) ?? throw new DeliveryException("The secret command could not start.");
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try { await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token)); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                throw new DeliveryException("The secret command timed out. Check that the SOPS/age store is unlocked.");
            }
            var value = (await output).Trim();
            if (process.ExitCode != 0 || value.Length == 0 || value.Any(char.IsControl))
                throw new DeliveryException($"The secret command could not read {key} from the SOPS/age store.");
            return value;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new DeliveryException("The configured secret command could not start.");
        }
    }

    private static string? Find() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Select(x => x.Trim().Trim('"')).Where(Path.IsPathFullyQualified)
        .SelectMany(dir => new[] { Path.Combine(dir, "secret.exe"), Path.Combine(dir, "secret.cmd") })
        .FirstOrDefault(File.Exists);
}

internal sealed class Destinations : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false
    });
    private readonly HttpClient webhookHttp = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    internal T3Client T3 => new(http, Endpoint());

    private static Uri Endpoint()
    {
        var configured = Environment.GetEnvironmentVariable("ANNOTATE_T3_URL");
        if (string.IsNullOrWhiteSpace(configured)) return AppPaths.LocalT3();
        if (!Uri.TryCreate(configured, UriKind.Absolute, out var uri)
            || (uri.Scheme != "https" && (uri.Scheme != "http" || !uri.IsLoopback))
            || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0
            || (uri.AbsolutePath != "/" && uri.AbsolutePath != "/mcp"))
            throw new DeliveryException("ANNOTATE_T3_URL must be a T3 HTTPS origin or a local HTTP origin.");
        return new Uri(uri.GetLeftPart(UriPartial.Authority));
    }

    internal async Task NewThread(Draft draft, string text)
    {
        if (DateTimeOffset.UtcNow >= draft.ExpiresAt)
            throw new DeliveryException("This image locator expired. Capture a new region to send it.");
        string environmentId;
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            try
            {
                using var descriptor = await http.GetFromJsonAsync<JsonDocument>(
                    new Uri(AppPaths.LocalT3(), "/.well-known/t3/environment"), timeout.Token);
                environmentId = descriptor?.RootElement.GetProperty("environmentId").GetString() ?? "";
                if (string.IsNullOrWhiteSpace(environmentId)) throw new JsonException();
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException
                or KeyNotFoundException or InvalidOperationException)
            {
                throw new DeliveryException("Start T3 Code on this Windows machine so the bot can locate the image.");
            }
        }

        var url = await SecretStore.Get("GROKBOT_WEBHOOK_URL");
        var auth = await SecretStore.Get("GROKBOT_WEBHOOK_AUTH");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target) || target.Scheme != "https" || target.UserInfo.Length > 0)
            throw new DeliveryException("The webhook URL in the secret store must be HTTPS.");

        var image = new ImageLocator("linked-path", draft.Path, "image/png", new FileInfo(draft.Path).Length, draft.ExpiresAt);
        var payload = new AnnotationPayload("t3code", "annotation", Environment.MachineName, environmentId,
            text, draft.Id, DateTimeOffset.UtcNow, image);
        await new Webhook(webhookHttp, TimeSpan.FromSeconds(20)).Send(target, auth, payload);
    }

    public void Dispose()
    {
        http.Dispose();
        webhookHttp.Dispose();
    }
}
