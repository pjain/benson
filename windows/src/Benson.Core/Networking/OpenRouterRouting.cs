using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Models;

namespace Benson.Core.Networking;

/// <summary>
/// Which of the companies behind OpenRouter may run a model. Benson decides it by itself before each request, without a
/// setting: only those that keep nothing and do not train on what they get, wherever that cannot break or slow the model.
/// <para>Claude gets none of it: Anthropic does not train on requests, keeps them for 30 days, and is where Claude is
/// fastest. A model with open weights runs in many places and goes only to those that keep nothing. A closed one only has
/// to be with somebody who does not train on it, or it would leave its maker's own servers. A model without such a place
/// that also calls tools goes the usual way.</para>
/// <para>It is decided from OpenRouter's public lists (<see cref="OpenRouterPrivacyStore"/>), never from a request that failed.</para>
/// </summary>
public readonly record struct OpenRouterRouting(bool DenyDataCollection, bool ZeroRetention = false, bool FastestFirst = false, bool LowestLatencyFirst = false)
{
    public bool IsOff => this == default;

    /// <summary>For short answers: whoever answers first is asked first. A model that is not sent anywhere in particular stays so.</summary>
    public OpenRouterRouting PreferringLatency => IsOff ? this : this with { LowestLatencyFirst = true };

    public static OpenRouterRouting For(string? modelId) => Automatic(modelId, OpenRouterPrivacyStore.Shared.Privacy);

    public static OpenRouterRouting Automatic(string? modelId, OpenRouterModelPrivacy? privacy)
    {
        string model = (modelId ?? string.Empty).Trim().ToLowerInvariant();
        if (model.Length == 0 || OpenRouterCatalog.UsesAnthropicMessagesApi(model)) return default;
        // Settings says of this one that it runs only where no data is kept, whatever the lists say.
        if (OpenRouterCatalog.QuickPicks.Any(p => p.OnFastestService && p.Id == model)) return new(true, ZeroRetention: true, FastestFirst: true);
        return privacy?.ZeroRetention.Contains(model) == true ? new(true, ZeroRetention: privacy.OpenWeight.Contains(model)) : default;
    }

    /// <summary>Only for a request that goes to OpenRouter.</summary>
    internal void AddTo(JsonObject body)
    {
        if (IsOff) return;
        var provider = new JsonObject();
        if (ZeroRetention) provider["zdr"] = true;
        if (DenyDataCollection) provider["data_collection"] = "deny";
        // Sorting would lead away from the fastest service. The next one takes over when the first has no room.
        if (FastestFirst) provider["only"] = new JsonArray([.. OpenRouterCatalog.FastestServices.Select(static s => (JsonNode)s)]);
        else if (LowestLatencyFirst) provider["sort"] = "latency";
        body["provider"] = provider;
        if (FastestFirst) body["service_tier"] = "ultrafast";
    }

    /// <summary>OpenRouter's ways of saying that nobody fits: "No endpoints found matching your data policy" and the like.</summary>
    public static bool IsNoMatchingProviderError(string? text) =>
        text is not null && new[] { "data policy", "no allowed providers", "routing requirements", "guardrail restriction", "zero data retention", "zdr" }
            .Any(cue => text.Contains(cue, StringComparison.OrdinalIgnoreCase));

    public string NoMatchingProviderMessage =>
        ZeroRetention ? "No OpenRouter provider that keeps no data is serving this model right now. Try again in a few minutes, or pick another model."
        : DenyDataCollection ? "No OpenRouter provider that skips training on your data is serving this model right now. Try again in a few minutes, or pick another model."
        : "OpenRouter has no provider for this model that fits your account's privacy settings. Check them on openrouter.ai, or pick another model.";
}

/// <param name="ZeroRetention">Models that somebody runs who keeps nothing and lets them call tools, which Benson always needs.</param>
/// <param name="OpenWeight">Models that anybody can run.</param>
public sealed record OpenRouterModelPrivacy(HashSet<string> ZeroRetention, HashSet<string> OpenWeight, DateTimeOffset FetchedAt)
{
    public static HashSet<string> ZeroRetentionIn(ReadOnlyMemory<byte> list) =>
        Models(list, "model_id", static e => OpenRouterCatalog.JsonArrayContainsString(e, "supported_parameters", "tools"));

    public static HashSet<string> OpenWeightIn(ReadOnlyMemory<byte> list) =>
        Models(list, "id", static e => e.TryGetProperty("is_open_weight", out var isOpen) && isOpen.ValueKind == JsonValueKind.True);

    private static HashSet<string> Models(ReadOnlyMemory<byte> list, string idName, Func<JsonElement, bool> counts)
    {
        using var doc = JsonDocument.Parse(list);
        return [.. from entry in doc.RootElement.GetProperty("data").EnumerateArray()
                   let id = OpenRouterCatalog.TryGetString(entry, idName)?.Trim().ToLowerInvariant()
                   where !string.IsNullOrEmpty(id) && counts(entry)
                   select id];
    }
}

/// <summary>
/// Keeps <see cref="OpenRouterModelPrivacy"/> fresh. A request only reads the saved lists, so it never waits for them. Both
/// are public: no key goes out with the question, and nothing about the user.
/// </summary>
public sealed class OpenRouterPrivacyStore(string? path = null, Func<Task<OpenRouterModelPrivacy>>? fetch = null)
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

    private readonly Lock _lock = new();
    private volatile OpenRouterModelPrivacy? _privacy = Read(path);
    private bool _isRefreshing;

    /// <summary>Knows nothing and asks nobody until the app says <see cref="Begin"/>.</summary>
    public static OpenRouterPrivacyStore Shared { get; internal set; } = new();

    public static void Begin() => Shared = new(Path.Combine(BensonPaths.DataDirectory, "openrouter_privacy.json"), FetchAsync);

    public OpenRouterModelPrivacy? Privacy => _privacy;

    /// <summary>Asks for new lists when there are none or they are a day old. The clock may have been wrong.</summary>
    public Task RefreshIfStale(DateTimeOffset? now = null) =>
        _privacy is { } known && ((now ?? DateTimeOffset.Now) - known.FetchedAt).Duration() <= MaxAge ? Task.CompletedTask : Refresh();

    /// <summary>What was known stays when it does not work.</summary>
    public Task Refresh()
    {
        lock (_lock)
        {
            if (fetch is null || _isRefreshing) return Task.CompletedTask;
            _isRefreshing = true;
        }
        return Task.Run(async () =>
        {
            try
            {
                var fresh = await fetch().ConfigureAwait(false);
                _privacy = fresh;
                if (path is null) return;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string arriving = path + ".tmp";
                await File.WriteAllTextAsync(arriving, JsonSerializer.Serialize(fresh)).ConfigureAwait(false);
                File.Move(arriving, path, overwrite: true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            finally
            {
                lock (_lock) _isRefreshing = false;
            }
        });
    }

    private static OpenRouterModelPrivacy? Read(string? path)
    {
        try
        {
            return path is not null && File.Exists(path) &&
                JsonSerializer.Deserialize<OpenRouterModelPrivacy>(File.ReadAllText(path)) is { ZeroRetention: not null, OpenWeight: not null } saved ? saved : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static async Task<OpenRouterModelPrivacy> FetchAsync()
    {
        using var client = LlmNetworking.CreateHardenedClient(TimeSpan.FromSeconds(20));
        var keepNothing = OpenRouterCatalog.FetchListAsync(client, "endpoints/zdr");
        var models = OpenRouterCatalog.FetchListAsync(client, "models");
        var known = new OpenRouterModelPrivacy(
            OpenRouterModelPrivacy.ZeroRetentionIn(await keepNothing.ConfigureAwait(false)),
            OpenRouterModelPrivacy.OpenWeightIn(await models.ConfigureAwait(false)), DateTimeOffset.Now);
        return known.ZeroRetention.Count > 0 && known.OpenWeight.Count > 0 ? known : throw new InvalidDataException("OpenRouter's lists have another form.");
    }
}
