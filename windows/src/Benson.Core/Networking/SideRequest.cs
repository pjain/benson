using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Networking;

/// <summary>
/// Asks the user's own AI something beside whatever Benson is doing: instructions, a question and pictures go in, plain text
/// comes out. No tools, no more of the screen than the pictures it is given, and the conversation with the user knows nothing
/// of it.
/// </summary>
public sealed record SideRequest(SideRequest.Route Through, string Instructions, string Text, IReadOnlyList<SideRequest.Picture> Pictures)
{
    /// <summary>How the model in use is reached.</summary>
    public enum Api
    {
        Messages,
        Responses,
        Chat
    }

    public sealed record Route(Api Api, string ModelId, string Key, string? BaseUrl = null);

    /// <param name="Name">What the AI is told it is.</param>
    public sealed record Picture(string Name, byte[] Jpeg);

    public sealed record Reply(string Text, LLMTokenUsage? Usage = null);

    private const int MostTokens = 2_000;
    private const int MostBytes = 2 * 1024 * 1024;
    private static readonly HttpClient Http = LlmNetworking.CreateHardenedClient(TimeSpan.FromSeconds(150));

    public async Task<Reply> SendAsync(CancellationToken ct = default)
    {
        using var request = Request(out var url);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw LLMClientException.HttpError((int)response.StatusCode, LlmNetworking.ScrubErrorBody(await LlmNetworking.ReadLimitedErrorBodyAsync(response.Content, 2_000, ct).ConfigureAwait(false), Through.Key));
        return ReplyIn(await LlmNetworking.ReadLimitedStringAsync(response.Content, MostBytes, ct).ConfigureAwait(false), url);
    }

    // ---------------- the request ----------------

    private HttpRequestMessage Request(out Uri url)
    {
        url = Through.Api switch
        {
            Api.Messages => AnthropicClient.ResolvedEndpointUrl(Through.BaseUrl),
            Api.Chat => CustomOpenAIClient.ResolvedEndpointUrl(Through.BaseUrl),
            _ => OpenAIClient.EndpointUri
        } ?? throw LLMClientException.InvalidEndpoint(PrivacyRedactor.RedactText(Through.BaseUrl ?? "(empty)"));
        if (Through.Api == Api.Chat) CustomOpenAIClient.ValidateEndpointSecurity(url, Through.Key, out _);
        var body = LlmNetworking.CreateSortedJsonContent(Body(url));
        return Through.Api switch
        {
            Api.Messages => AnthropicClient.CreateRequest(Through.Key, body, Through.BaseUrl, acceptSse: false, betaHeader: null),
            Api.Chat => CustomOpenAIClient.CreateRequest(url, Through.Key, body, acceptSse: false),
            _ => OpenAIClient.CreateRequest(Through.Key, body, acceptSse: false)
        };
    }

    internal JsonObject Body(Uri url)
    {
        var said = new JsonObject { ["role"] = "user", ["content"] = Content() };
        var body = new JsonObject { ["model"] = Through.ModelId };
        switch (Through.Api)
        {
            case Api.Messages:
                body["max_tokens"] = MostTokens;
                body["output_config"] = new JsonObject { ["effort"] = "low" };
                body["system"] = Instructions;
                body["messages"] = new JsonArray(said);
                break;
            case Api.Chat:
                body["max_tokens"] = MostTokens;
                body["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = Instructions }, said);
                if (OpenRouterCatalog.IsOpenRouter(url))
                {
                    // A model that is told nothing thinks as long as its maker chose, and the answer has to fit in as well.
                    body["reasoning_effort"] = "low";
                    OpenRouterRouting.For(Through.ModelId).AddTo(body);
                }
                break;
            default:
                body["max_output_tokens"] = MostTokens;
                body["instructions"] = Instructions;
                body["input"] = new JsonArray(said);
                body["reasoning"] = new JsonObject { ["effort"] = "low" };
                body["store"] = false;
                break;
        }
        return body;
    }

    /// <summary>Text alone stays text. Each picture stands behind its name, and all of them before the question.</summary>
    private JsonNode Content()
    {
        bool isResponses = Through.Api == Api.Responses;
        if (!isResponses && Pictures.Count == 0) return JsonValue.Create(Text)!;
        JsonObject Words(string text) => new() { ["type"] = isResponses ? "input_text" : "text", ["text"] = text };
        var parts = new JsonArray();
        foreach (var (name, jpeg) in Pictures)
        {
            string data = Convert.ToBase64String(jpeg), address = $"data:image/jpeg;base64,{data}";
            parts.Add(Words($"{name}:"));
            parts.Add(Through.Api switch
            {
                Api.Messages => new JsonObject { ["type"] = "image", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = data } },
                Api.Chat => new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = address } },
                _ => new JsonObject { ["type"] = "input_image", ["image_url"] = address }
            });
        }
        parts.Add(Words(Text));
        return parts;
    }

    // ---------------- the answer ----------------

    internal Reply ReplyIn(string json, Uri url)
    {
        using var document = ParseOrNull(json);
        if (document?.RootElement is not { ValueKind: JsonValueKind.Object } root) return new(string.Empty);
        switch (Through.Api)
        {
            case Api.Messages:
                return new(TextOf(Items(root, "content"), "text"), AnthropicClient.ParseUsage(root, Through.ModelId, serverWebSearches: 0, url));
            case Api.Chat:
                string text = Items(root, "choices").Select(static c => c.ValueKind == JsonValueKind.Object && c.TryGetProperty("message", out var m) ? TextIn(m, "content") : null).FirstOrDefault() ?? string.Empty;
                return new(text, CustomOpenAIClient.ParseUsage(root, Through.ModelId, CustomOpenAIClient.IsLocalEndpoint(url), url));
            default:
                return new(TextOf(Items(root, "output").SelectMany(static o => Items(o, "content")), "output_text"), OpenAIClient.ParseUsage(root, Through.ModelId));
        }
    }

    private static JsonDocument? ParseOrNull(string json)
    {
        try { return JsonDocument.Parse(json); }
        catch (JsonException) { return null; }
    }

    private static IEnumerable<JsonElement> Items(JsonElement owner, string name) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];

    private static string? TextIn(JsonElement owner, string name) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

    private static string TextOf(IEnumerable<JsonElement> parts, string kind) =>
        string.Concat(parts.Where(p => TextIn(p, "type") == kind).Select(static p => TextIn(p, "text")));

    // ---------------- when it does not work ----------------

    /// <summary>The AI was only busy, or the connection is gone for the moment.</summary>
    public static bool MayPass(Exception error) => LlmErrorClassifier.KindOf(error) is
        LlmErrorKind.RateLimited or LlmErrorKind.Overloaded or LlmErrorKind.ServerError or LlmErrorKind.Timeout or LlmErrorKind.Network or LlmErrorKind.Offline;

    /// <summary>For the user, in plain words.</summary>
    public static string Explain(Exception error) => LlmErrorClassifier.KindOf(error) switch
    {
        LlmErrorKind.InvalidKey or LlmErrorKind.Permission => "Your AI provider turned the key down.",
        LlmErrorKind.Billing => "Your AI account has no credit left.",
        LlmErrorKind.RateLimited or LlmErrorKind.Overloaded => "Your AI is busy. Try again in a moment.",
        LlmErrorKind.MissingKey => "No AI is set up.",
        LlmErrorKind.Offline => "There is no internet connection.",
        _ => "Your AI did not answer. Try again."
    };
}
