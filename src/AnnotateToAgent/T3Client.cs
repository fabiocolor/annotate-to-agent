using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AnnotateToAgent;

internal sealed class T3Client(HttpClient http, Uri origin, string? stateFolder = null)
{
    private readonly Uri endpoint = new(origin, "/mcp");
    private string StateFolder => stateFolder ?? AppPaths.Root;
    private string TokenFile => Path.Combine(StateFolder,
        "t3-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(origin.Authority + origin.Scheme))) + ".bin");

    internal async Task<IReadOnlyList<DestinationThread>> Recent()
    {
        using var call = new McpSession(http, endpoint, ReadToken());
        await call.Initialize();
        var result = await call.Tool("t3_thread_list", new { allProjects = true, settled = false, limit = 30 });
        return result.GetProperty("threads").EnumerateArray().Select(t => new DestinationThread(
            t.GetProperty("threadId").GetString()!, t.GetProperty("title").GetString()!,
            t.GetProperty("projectId").GetString()!)).ToArray();
    }

    internal async Task Send(DestinationThread thread, Draft draft, string text)
    {
        using var call = new McpSession(http, endpoint, ReadToken());
        await call.Initialize();
        using var image = File.OpenRead(draft.Path);
        var name = $"annotation-{draft.Id:N}.png";
        const string mimeType = "image/png";
        var sizeBytes = image.Length;
        if (sizeBytes > 10 * 1024 * 1024)
            throw new DeliveryException("T3 accepts PNG images up to 10 MiB. Capture a smaller region.");
        var prepared = await call.Tool("t3_attachment_prepare_upload", new
        {
            upload = new { type = "image", name, mimeType, sizeBytes }
        });
        var id = prepared.GetProperty("attachmentId").GetString();
        try
        {
            var raw = prepared.TryGetProperty("uploadUrl", out var absolute)
                ? absolute.GetString() : prepared.GetProperty("relativeUrl").GetString();
            if (!Uri.TryCreate(origin, raw, out var url) || url.GetLeftPart(UriPartial.Authority) != origin.GetLeftPart(UriPartial.Authority)
                || !url.AbsolutePath.StartsWith("/api/attachments/upload/", StringComparison.Ordinal))
                throw new DeliveryException("T3 returned an unexpected upload address.");

            using var content = new StreamContent(image);
            content.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
            content.Headers.ContentLength = sizeBytes;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var upload = await http.PostAsync(url, content, timeout.Token);
            if (!upload.IsSuccessStatusCode)
                throw new DeliveryException($"T3 rejected the image upload (HTTP {(int)upload.StatusCode}).");
        }
        catch
        {
            try { await call.Tool("t3_attachment_discard", new { attachmentId = id }); }
            catch (Exception ex) when (ex is DeliveryException or HttpRequestException or OperationCanceledException or JsonException) { }
            throw;
        }

        try
        {
            await call.Tool("t3_thread_send_attachments", new
            {
                threadId = thread.Id, message = text,
                attachments = new[] { new { id, type = "image", name, mimeType, sizeBytes } }
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            throw new DeliveryException("T3 did not confirm the message. Check the thread before retrying.");
        }
    }

    internal async Task Connect(CancellationToken cancellation, Action<Uri>? openApproval = null)
    {
        var state = RandomUrlToken();
        var verifier = RandomUrlToken();
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/callback";
        var registrationUrl = new Uri(origin, "/oauth/mcp/register");
        using var register = await http.PostAsJsonAsync(registrationUrl, new
        {
            client_name = "Annotate-to-Agent", redirect_uris = new[] { redirect },
            grant_types = new[] { "authorization_code" }, response_types = new[] { "code" },
            token_endpoint_auth_method = "none"
        }, cancellation);
        if (!register.IsSuccessStatusCode)
            throw new DeliveryException($"T3 could not register the client (HTTP {(int)register.StatusCode}).");
        using var registered = JsonDocument.Parse(await register.Content.ReadAsStringAsync(cancellation));
        var clientId = registered.RootElement.GetProperty("client_id").GetString()!;
        var query = new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = redirect,
            ["code_challenge"] = challenge, ["code_challenge_method"] = "S256",
            ["state"] = state, ["resource"] = endpoint.AbsoluteUri
        };
        var authorization = new Uri(origin, "/oauth/mcp/authorize?" + string.Join("&",
            query.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}")));
        if (openApproval is not null) openApproval(authorization);
        else Process.Start(new ProcessStartInfo(authorization.AbsoluteUri) { UseShellExecute = true })?.Dispose();

        var code = await ReceiveCode(listener, state, cancellation);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect,
            ["client_id"] = clientId, ["code_verifier"] = verifier, ["resource"] = endpoint.AbsoluteUri
        });
        using var token = await http.PostAsync(new Uri(origin, "/oauth/mcp/token"), form, cancellation);
        if (!token.IsSuccessStatusCode)
            throw new DeliveryException($"T3 could not complete sign-in (HTTP {(int)token.StatusCode}).");
        using var issued = JsonDocument.Parse(await token.Content.ReadAsStringAsync(cancellation));
        var scope = issued.RootElement.GetProperty("scope").GetString();
        if (scope?.Split(' ').Contains("orchestration:operate") != true)
            throw new DeliveryException("T3 granted read-only access. Connect again and approve Approval required to send.");
        SaveToken(issued.RootElement.GetProperty("access_token").GetString()!);
    }

    private static async Task<string> ReceiveCode(TcpListener listener, string state, CancellationToken cancellation)
    {
        while (true)
        {
            using var socket = await listener.AcceptTcpClientAsync(cancellation);
            using var limited = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limited.CancelAfter(TimeSpan.FromSeconds(5));
            using var stream = socket.GetStream();
            try
            {
                // Read a single bounded HTTP request line from the loopback browser callback.
                var buffer = new byte[4096];
                var length = 0;
                while (length < buffer.Length && await stream.ReadAsync(buffer.AsMemory(length, 1), limited.Token) == 1)
                    if (buffer[length++] == '\n') break;
                var line = Encoding.ASCII.GetString(buffer, 0, length).TrimEnd().Split(' ');
                string? code = null;
                var matching = false;
                if (line.Length == 3 && line[0] == "GET" && line[1].StartsWith("/callback?", StringComparison.Ordinal)
                    && Uri.TryCreate("http://127.0.0.1" + line[1], UriKind.Absolute, out var callback))
                {
                    var fields = System.Web.HttpUtility.ParseQueryString(callback.Query);
                    matching = fields["state"] == state;
                    if (matching) code = fields["code"];
                }
                // Drain the headers so the browser sees a clean socket close after the response.
                var end = 0u;
                for (var i = 0; i < 16384 && await stream.ReadAsync(buffer.AsMemory(0, 1), limited.Token) == 1; i++)
                {
                    end = (end << 8) | buffer[0];
                    if (end == 0x0d0a0d0a) break;
                }
                var reply = code is not null ? "Return to Annotate-to-Agent to complete sign-in."
                    : "T3 sign-in did not complete. Return to Annotate-to-Agent.";
                var status = matching ? "200 OK" : "400 Bad Request";
                var response = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/plain\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: {reply.Length}\r\n\r\n{reply}");
                await stream.WriteAsync(response, limited.Token);
                if (matching) return code ?? throw new DeliveryException("T3 approval was declined.");
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { }
            catch (IOException) when (!cancellation.IsCancellationRequested) { }
        }
    }

    private string ReadToken()
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), null,
                DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new DeliveryException("Connect to T3 to load recent threads.");
        }
    }

    private void SaveToken(string token)
    {
        Directory.CreateDirectory(StateFolder);
        var pending = TokenFile + ".tmp";
        try
        {
            File.WriteAllBytes(pending,
                ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
            File.Move(pending, TokenFile, overwrite: true);
        }
        finally { AnnotationStore.Delete(pending); }
    }

    private static string RandomUrlToken() => Base64Url(RandomNumberGenerator.GetBytes(32));
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
