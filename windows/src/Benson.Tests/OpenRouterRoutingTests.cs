using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture, NonParallelizable]
public sealed class OpenRouterRoutingTests
{
    private const string DeepSeek = OpenRouterCatalog.DeepSeekFlashModel, Glm = "z-ai/glm-5.4", Gemini = "google/gemini-3.8-flash";

    private static readonly OpenRouterModelPrivacy Lists = new(
        [DeepSeek, Glm, Gemini, OpenRouterCatalog.HaikuModel],
        [DeepSeek, Glm, "moonshotai/kimi-k3.1-pro"], DateTimeOffset.Now);

    private static readonly OpenRouterRouting KeepsNothing = new(true, ZeroRetention: true), Fastest = new(true, true, true);

    [TearDown]
    public void Forget() => OpenRouterPrivacyStore.Shared = new();

    private static async Task Know(OpenRouterModelPrivacy lists)
    {
        OpenRouterPrivacyStore.Shared = new(fetch: () => Task.FromResult(lists));
        await OpenRouterPrivacyStore.Shared.RefreshIfStale();
    }

    // ---------------- which model gets what ----------------

    /// <summary>The lists name services for Haiku that keep nothing as well. It stays where it is fast.</summary>
    [Test]
    public void ClaudeIsSentNowhereInParticular([Values(OpenRouterCatalog.HaikuModel, " Anthropic/Claude-Sonnet-5.5 ", "anthropic/claude-opus-5.5")] string model)
    {
        Assert.That(OpenRouterRouting.Automatic(model, null), Is.EqualTo(default(OpenRouterRouting)));
        Assert.That(OpenRouterRouting.Automatic(model, Lists), Is.EqualTo(default(OpenRouterRouting)));
    }

    [Test]
    public void AnOpenModelGoesOnlyToThoseWhoKeepNothing()
    {
        Assert.That(OpenRouterRouting.Automatic($" {Glm.ToUpperInvariant()} ", Lists), Is.EqualTo(KeepsNothing));
        Assert.That(OpenRouterRouting.Automatic(Gemini, Lists), Is.EqualTo(new OpenRouterRouting(true)), "a closed one keeps its maker's own servers");
        foreach (string model in new[] { "moonshotai/kimi-k3.1-pro", "openai/gpt-6-luna", "  ", "" })
            Assert.That(OpenRouterRouting.Automatic(model, Lists).IsOff, Is.True, model);
        Assert.That(OpenRouterRouting.Automatic(Glm, null).IsOff, Is.True, "nobody knows until the lists are there");
    }

    /// <summary>Settings promises it, so a list without such a service changes nothing.</summary>
    [Test]
    public void TheQuickPickIsPrivateAndFastWhateverTheListsSay()
    {
        foreach (var lists in new[] { null, Lists, new OpenRouterModelPrivacy([], [DeepSeek], DateTimeOffset.Now) })
            Assert.That(OpenRouterRouting.Automatic(" DeepSeek/DeepSeek-V4.1-Flash-1214 ", lists), Is.EqualTo(Fastest));
    }

    // ---------------- what is sent ----------------

    /// <summary>In alphabetical order, as the main request writes everything.</summary>
    private static string? Provider(JsonNode body) => body["provider"] is not JsonObject provider ? null
        : new JsonObject(provider.OrderBy(static p => p.Key, StringComparer.Ordinal).Select(static p => KeyValuePair.Create(p.Key, p.Value?.DeepClone()))).ToJsonString();

    private static JsonNode Chat(string model, string url = OpenRouterCatalog.BaseUrl)
    {
        var payload = new LLMRequestPayload("sys", [new ConversationMessage(ConversationRole.User, "hi")], model, "sk-or-v1-test", ModelTier.Fast, ReasoningEffortLevel.Lowest, url);
        using var request = CustomOpenAIClient.BuildHttpRequest(payload, CustomOpenAIClient.ResolvedEndpointUrl(url)!, acceptSse: true);
        return JsonNode.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult())!;
    }

    [Test]
    public void EachWishIsSentByItself()
    {
        string? Sent(OpenRouterRouting routing)
        {
            var body = new JsonObject();
            routing.AddTo(body);
            return body.Count == 0 ? null : body.ToJsonString();
        }
        Assert.That(Sent(default), Is.Null);
        Assert.That(Sent(default(OpenRouterRouting).PreferringLatency), Is.Null, "a model that goes the usual way stays so");
        Assert.That(Sent(new(true)), Is.EqualTo("""{"provider":{"data_collection":"deny"}}"""));
        Assert.That(Sent(KeepsNothing), Is.EqualTo("""{"provider":{"zdr":true,"data_collection":"deny"}}"""));
        Assert.That(Sent(KeepsNothing.PreferringLatency), Is.EqualTo("""{"provider":{"zdr":true,"data_collection":"deny","sort":"latency"}}"""));
        Assert.That(Sent(Fastest.PreferringLatency), Does.Not.Contain("sort").And.Contain("\"service_tier\":\"ultrafast\""), "sorting never reaches the fastest service");
    }

    /// <summary>Everything that asks the user's model goes to the same places: the task, a question beside it, and one while they speak.</summary>
    [Test]
    public async Task EveryRequestAsksForThem()
    {
        const string quick = """{"data_collection":"deny","sort":"latency","zdr":true}""", plain = """{"data_collection":"deny","zdr":true}""";
        static JsonNode Aside(string model) => new SideRequest(new(SideRequest.Api.Chat, model, "sk-or-v1-test", OpenRouterCatalog.BaseUrl), "sys", "hi", []).Body(new($"{OpenRouterCatalog.BaseUrl}/chat/completions"));
        Assert.That((Provider(Chat(Glm)), Provider(Aside(Glm)), Provider(EarlyQuestionClient.Body("sys", "hi", 20, Glm))), Is.EqualTo(((string?)null, (string?)null, (string?)null)));

        await Know(Lists);
        Assert.That((Provider(Chat(Glm)), Provider(Aside(Glm)), Provider(EarlyQuestionClient.Body("sys", "hi", 20, Glm))), Is.EqualTo((quick, plain, quick)));
        Assert.That(Provider(Chat(Gemini)), Is.EqualTo("""{"data_collection":"deny","sort":"latency"}"""));
        foreach (string model in new[] { Glm, Gemini })
            Assert.That((Chat(model)["service_tier"], (int?)Chat(model)["max_tokens"]), Is.EqualTo(((JsonNode?)null, (int?)4096)), "the fastest service of another model can cost many times more");
        Assert.That(Provider(EarlyQuestionClient.Body("sys", "hi", 20, OpenRouterCatalog.HaikuModel)), Is.Null);
    }

    [Test]
    public async Task AnotherServerGetsNoneOfIt([Values("http://localhost:11434/v1", "https://ai-gateway.vercel.sh/v1", "https://openrouter.ai.example.com/v1")] string url)
    {
        await Know(Lists);
        foreach (string model in new[] { Glm, DeepSeek }) Assert.That((Provider(Chat(model, url)), Chat(model, url)["service_tier"]), Is.EqualTo(((string?)null, (JsonNode?)null)));
    }

    // ---------------- the lists ----------------

    [Test]
    public void TheListsAreRead()
    {
        Assert.That(OpenRouterModelPrivacy.ZeroRetentionIn(Encoding.UTF8.GetBytes("""
            {"data":[
                {"model_id":"deepseek/deepseek-v4.1-flash-1214","supported_parameters":["tools","reasoning"]},
                {"model_id":"vendor/no-tools","supported_parameters":["temperature"]},
                {"model_id":"Z-AI/GLM-5.4","supported_parameters":["tools"]},
                {"provider_name":"no model"}
            ]}
            """)), Is.EquivalentTo(new[] { DeepSeek, Glm }));
        Assert.That(OpenRouterModelPrivacy.OpenWeightIn(Encoding.UTF8.GetBytes("""
            {"data":[
                {"id":"deepseek/deepseek-v4.1-flash-1214","is_open_weight":true},
                {"id":"anthropic/claude-haiku-5.5","is_open_weight":false},
                {"id":"vendor/unknown"}
            ]}
            """)), Is.EquivalentTo(new[] { DeepSeek }));
    }

    [Test]
    public async Task TheListsAreKeptAndMadeNewOnceADay()
    {
        using var folder = new NameCheckTests.TempFolder();
        string file = Path.Combine(folder.Path, "deeper", "openrouter_privacy.json");
        int asked = 0;
        Task<OpenRouterModelPrivacy> Fetch() { asked++; return Task.FromResult(Lists); }

        var store = new OpenRouterPrivacyStore(file, Fetch);
        Assert.That(store.Privacy, Is.Null);
        await store.RefreshIfStale();
        await store.RefreshIfStale();
        Assert.That(asked, Is.EqualTo(1));
        await store.RefreshIfStale(DateTimeOffset.Now.AddDays(2));
        await store.RefreshIfStale(DateTimeOffset.Now.AddDays(-2));
        Assert.That(asked, Is.EqualTo(3), "a clock that was wrong does not stop it for good");

        var later = new OpenRouterPrivacyStore(file, () => throw new HttpRequestException());
        Assert.That(later.Privacy!.ZeroRetention, Is.EquivalentTo(Lists.ZeroRetention));
        await later.Refresh();
        await later.Refresh();
        Assert.That(later.Privacy!.OpenWeight, Is.EquivalentTo(Lists.OpenWeight), "what was known stays when it does not work");

        File.WriteAllText(file, "{}");
        Assert.That(new OpenRouterPrivacyStore(file).Privacy, Is.Null);
        File.WriteAllText(file, "not json");
        Assert.That(new OpenRouterPrivacyStore(file).Privacy, Is.Null);
    }

    /// <summary>The tests, and whoever only uses the library, read no file of the user and ask nobody.</summary>
    [Test]
    public async Task NothingIsAskedBeforeTheAppBegins()
    {
        await OpenRouterPrivacyStore.Shared.RefreshIfStale();
        await OpenRouterPrivacyStore.Shared.Refresh();
        Assert.That(OpenRouterPrivacyStore.Shared.Privacy, Is.Null);
    }

    // ---------------- nobody fits ----------------

    [Test]
    public void NobodyFitsIsSaidPlainly()
    {
        var policy = LLMClientException.HttpError(404,
            """{"error":{"message":"No endpoints found matching your data policy (Zero data retention). Configure: https://openrouter.ai/settings/privacy","code":404}}""");
        var routing503 = LLMClientException.HttpError(503, "There is no available model provider that meets your routing requirements");
        var inStream = LLMClientException.ServerStreamError("api_error", "No allowed providers are available for the selected model.");
        foreach (var error in new[] { policy, routing503, inStream })
        {
            Assert.That(LlmErrorClassifier.KindOf(error), Is.EqualTo(LlmErrorKind.NoMatchingProvider), error.Message);
            Assert.That(LlmRetryPolicy.IsTransient(error, new LlmRetryHint(ShouldRetry: true)), Is.False, "asking again cannot help");
        }
        Assert.That(LlmErrorClassifier.KindOf(LLMClientException.HttpError(404, """{"error":{"message":"model not found"}}""")), Is.EqualTo(LlmErrorKind.ModelNotFound));
        Assert.That(LlmErrorClassifier.KindOf(LLMClientException.HttpError(503, "overloaded")), Is.EqualTo(LlmErrorKind.Overloaded));

        string Said(OpenRouterRouting routing) => LlmErrorClassifier.Present(policy, "OpenRouter", routing: routing).Message;
        Assert.That(Said(KeepsNothing), Is.EqualTo("No OpenRouter provider that keeps no data is serving this model right now. Try again in a few minutes, or pick another model."));
        Assert.That(Said(new(true)), Is.EqualTo("No OpenRouter provider that skips training on your data is serving this model right now. Try again in a few minutes, or pick another model."));
        Assert.That(Said(default), Is.EqualTo("OpenRouter has no provider for this model that fits your account's privacy settings. Check them on openrouter.ai, or pick another model."));

        var friendly = ErrorPresenter.Present(LlmErrorClassifier.Present(policy, "OpenRouter", routing: KeepsNothing), LLMProviderChoice.OpenRouter);
        Assert.That((friendly.Kind, friendly.PillLabel, friendly.Action, friendly.Message),
            Is.EqualTo((FriendlyErrorKind.ModelUnavailable, "No provider", FriendlyErrorAction.OpenSettings(), Said(KeepsNothing))));
        Assert.That(ErrorPresenter.Present("API error: API HTTP 404: {\"error\":{\"message\":\"No endpoints found matching your data policy\"}}", LLMProviderChoice.OpenRouter, KeepsNothing), Is.EqualTo(friendly));
        Assert.That(ErrorPresenter.Present("API error: API HTTP 404: model_not_found", LLMProviderChoice.OpenRouter)?.PillLabel, Is.EqualTo("Model unavailable"));
    }
}
