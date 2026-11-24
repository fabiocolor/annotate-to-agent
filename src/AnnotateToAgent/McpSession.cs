using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace AnnotateToAgent;

internal sealed class McpSession(HttpClient http, Uri endpoint, string token) : IDisposable
{
    private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(90));
    private string? sessionId;
    private string protocol = "2025-03-26";
    private int requestId;

    internal async Task Initialize()
    {
        var initialized = await Rpc("initialize", new
        {
            protocolVersion = protocol, capabilities = new { },
            clientInfo = new { name = "Annotate-to-Agent", version = "1.0.0" }
        });
        protocol = initialized.GetProperty("protocolVersion").GetString()!;
        await Rpc("notifications/initialized", null, notification: true);
    }

    internal async Task<JsonElement> Tool(string name, object arguments)
    {
        var result = await Rpc("tools/call", new { name, arguments });
        if (result.TryGetProperty("isError", out var failed) && failed.ValueKind == JsonValueKind.True)
            throw new DeliveryException($"T3 declined {name}. Check the connection approval and target thread.");
        if (result.TryGetProperty("structuredContent", out var structured)) return structured;
        if (result.TryGetProperty("content", out var content))
            foreach (var item in content.EnumerateArray())
                if (item.TryGetProperty("text", out var text) && text.GetString() is { } json)
                {
                    try
                    {
                        using var document = JsonDocument.Parse(json);
                        return document.RootElement.Clone();
                    }
                    catch (JsonException) { }
                }
        return result;
    }

    private async Task<JsonElement> Rpc(string method, object? args, bool notification = false)
    {
        var id = ++requestId;
        var body = new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["method"] = method };
        if (!notification) body["id"] = id;
        if (args is not null) body["params"] = args;
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (method != "initialize") request.Headers.Add("MCP-Protocol-Version", protocol);
        if (sessionId is not null) request.Headers.Add("Mcp-Session-Id", sessionId);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new DeliveryException("T3 authorization was declined or expired. Connect to T3 again.");
        if (!response.IsSuccessStatusCode)
        {
            if (method == "tools/call" && (int)response.StatusCode >= 500)
                throw new HttpRequestException("T3 did not confirm the request.");
            throw new DeliveryException($"T3 MCP returned HTTP {(int)response.StatusCode}.");
        }
        if (response.Headers.TryGetValues("Mcp-Session-Id", out var sessions)) sessionId = sessions.First();
        if (notification) return default;

        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            using var lines = new StreamReader(stream);
            var data = new List<string>();
            while (await lines.ReadLineAsync(timeout.Token) is { } line)
            {
                if (line.StartsWith("data:", StringComparison.Ordinal)) data.Add(line[5..].TrimStart());
                if (line.Length != 0 || data.Count == 0) continue;
                using var evt = JsonDocument.Parse(string.Join("\n", data));
                data.Clear();
                if (evt.RootElement.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number
                    && value.GetInt32() == id)
                    return Result(evt.RootElement);
            }
            throw new HttpRequestException("T3 closed the MCP stream before confirming the request.");
        }
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
        return Result(doc.RootElement);
    }

    private static JsonElement Result(JsonElement message)
    {
        if (message.TryGetProperty("result", out var result)) return result.Clone();
        throw new DeliveryException("T3 rejected the MCP request.");
    }

    public void Dispose() => timeout.Dispose();
}
