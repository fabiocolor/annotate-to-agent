using System.Text.RegularExpressions;

namespace AnnotateToAgent;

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

    internal async Task<int> Send(string json)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false); }
        catch (TaskCanceledException)
        {
            throw new DeliveryException("No answer from @bot in 20 s.");
        }
        catch (HttpRequestException)
        {
            throw new DeliveryException("Could not reach @bot (no internet?).");
        }
        using (response)
        {
            var status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
                throw new DeliveryException($"@bot returned HTTP {status}.");
            return status;
        }
    }
}
