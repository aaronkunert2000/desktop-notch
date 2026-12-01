using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;

namespace Notch.Services;

public sealed record MailDraft(string Subject, string Body, string Question);

/// <summary>Minimaler Client für die Anthropic Messages API (ohne SDK).</summary>
public sealed class ClaudeClient
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectCallback = async (ctx, ct) =>
        {
            // IPv4 zuerst: auf Netzen ohne IPv6-Route scheitert sonst der Verbindungsaufbau (WSAENETUNREACH)
            var addrs = await System.Net.Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct);
            var ordered = addrs.OrderBy(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1);
            Exception? last = null;
            foreach (var a in ordered)
            {
                var s = new System.Net.Sockets.Socket(a.AddressFamily, System.Net.Sockets.SocketType.Stream,
                    System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await s.ConnectAsync(new System.Net.IPEndPoint(a, ctx.DnsEndPoint.Port), ct);
                    return new System.Net.Sockets.NetworkStream(s, ownsSocket: true);
                }
                catch (Exception ex) { last = ex; s.Dispose(); }
            }
            throw last ?? new HttpRequestException("Keine Adresse für " + ctx.DnsEndPoint.Host);
        }
    }) { Timeout = TimeSpan.FromSeconds(120) };

    private readonly string _model;

    public ClaudeClient(string model) => _model = model;

    public async Task<string> AskAsync(AnalysisInput input, string prompt, CancellationToken ct = default)
    {
        var key = ClaudeCredentials.Load()
                  ?? throw new InvalidOperationException("Claude-API-Key fehlt (Tray → Claude-API-Key …)");

        var content = new JsonArray();
        foreach (var block in input.Blocks) content.Add(block.DeepClone());
        content.Add(new JsonObject { ["type"] = "text", ["text"] = prompt });

        var body = new JsonObject
        {
            ["model"] = _model,
            ["max_tokens"] = 1500,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = content }),
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("x-api-key", key);
        request.Headers.Add("anthropic-version", "2023-06-01");

        using var response = await Http.SendAsync(request, ct);
        var json = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(ErrorText(json, (int)response.StatusCode));

        var text = new StringBuilder();
        if (JsonNode.Parse(json)?["content"] is JsonArray parts)
        {
            foreach (var part in parts)
                if (part?["type"]?.GetValue<string>() == "text")
                    text.Append(part["text"]?.GetValue<string>());
        }
        return text.ToString().Trim();
    }

    public Task<string> AnalyzeAsync(AnalysisInput input, string fileName, CancellationToken ct = default) =>
        AskAsync(input,
            $"Worum geht es in dieser Datei ({fileName})? Antworte auf Deutsch in höchstens 6 knappen Sätzen oder " +
            "Stichpunkten: Thema, Kernaussagen, ggf. nötige Aktionen oder Fristen. Keine Einleitung.", ct);

    public async Task<MailDraft> DraftMailAsync(AnalysisInput input, string fileName, string? instruction,
        CancellationToken ct = default)
    {
        var prompt =
            $"Schreibe einen E-Mail-Entwurf. Die Datei \"{fileName}\" wird als Anhang mitgesendet; " +
            "nutze ihren Inhalt, um den Zweck der Mail zu treffen. Deutsch, knapp, höflich und direkt, im Zweifel Sie-Form, " +
            "Gruß \"Viele Grüße\\nAaron\". " +
            (string.IsNullOrWhiteSpace(instruction) ? "" : $"Anweisung des Absenders: {instruction.Trim()}. ") +
            "Ist der Zweck der Mail unklar, formuliere in \"question\" eine kurze Rückfrage, sonst lasse es leer. " +
            "Antworte ausschließlich mit JSON: {\"subject\":\"…\",\"body\":\"…\",\"question\":\"…\"}";

        var text = await AskAsync(input, prompt, ct);
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return new MailDraft("", text, "");

        try
        {
            var n = JsonNode.Parse(text[start..(end + 1)]);
            return new MailDraft(
                n?["subject"]?.GetValue<string>() ?? "",
                n?["body"]?.GetValue<string>() ?? "",
                n?["question"]?.GetValue<string>() ?? "");
        }
        catch (Exception ex)
        {
            Log.Error("Mail-Entwurf nicht als JSON lesbar", ex);
            return new MailDraft("", text, "");
        }
    }

    private static string ErrorText(string json, int status)
    {
        try
        {
            var message = JsonNode.Parse(json)?["error"]?["message"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(message)) return $"Claude-API {status}: {message}";
        }
        catch
        {
            // kein JSON
        }
        return $"Claude-API-Fehler {status}";
    }
}
