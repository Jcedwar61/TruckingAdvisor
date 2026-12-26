using Xunit;
using System.Net;
using System.Text;
using System.Text.Json;
using TruckingAdvisor.AI;
using TruckingAdvisor.Shared.Interfaces;

namespace TruckingAdvisor.Core.Tests;

/// <summary>Free AI services: used first, never cost money, and make way for the next one when their allowance is gone.</summary>
public class FreeAiTests
{
    private sealed class Api : HttpMessageHandler
    {
        public readonly List<(string Url, string? Auth, string Model, JsonElement Body)> Requests = new();
        public Func<string, string, (int Status, string Body)?>? Answer;   // (url, model); null = a normal reply

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string url = request.RequestUri!.ToString();
            var json = JsonDocument.Parse(request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(ct)).RootElement.Clone();
            string model = json.TryGetProperty("model", out var m) ? m.GetString()! : "";
            lock (Requests) Requests.Add((url, request.Headers.Authorization?.ToString(), model, json));
            var (status, body) = Answer?.Invoke(url, model) ?? (200, Reply($"{request.RequestUri.Host}:{model}"));
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static string Reply(string text) => JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = text } } }, usage = new { prompt_tokens = 5, completion_tokens = 5 } });

    private sealed class Rig
    {
        public readonly Api Api = new();
        public readonly AiSettings Settings = new() { GlobalAiEnabled = true };
        public readonly AiUsageTracker Usage = new();
        public readonly Dictionary<AiLlmProvider, string> Keys = new();
        public DateTime Now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
        public LlmRouter Router;
        public Rig(params AiLlmProvider[] keys)
        {
            foreach (var k in keys) Keys[k] = "key-" + k;
            string? Key(AiLlmProvider p) => Keys.TryGetValue(p, out var k) ? k : null;
            Router = new LlmRouter(new OpenAiClientService(Settings, Usage, () => Key(AiLlmProvider.OpenAI), Api),
                new DeepSeekClient(Settings, Usage, () => Key(AiLlmProvider.DeepSeek), Api), Settings,
                FreeAiCatalog.All.Select(p => new FreeAiClient(p, Settings, Usage, () => Key(p.Id), Api, () => Now)).ToList());
        }
        public Task<LlmResult?> Ask(LlmJob job = LlmJob.Reply, CancellationToken ct = default) => Router.CompleteAsync("s", "u", 80, job, ct);
    }

    [Fact]
    public async Task FreeAi_GoesFirst_CostsNothing_AndSendsEachKeyOnlyToItsOwnService()
    {
        var r = new Rig(AiLlmProvider.OpenAI, AiLlmProvider.Gemini, AiLlmProvider.Groq);
        Assert.StartsWith("api.groq.com:", (await r.Ask())!.Text);                                       // quickest answers
        Assert.StartsWith("generativelanguage.googleapis.com:", (await r.Ask(LlmJob.Conversation))!.Text); // better writer
        Assert.Equal(0m, r.Usage.Data.Today.EstimatedCostUsd);
        Assert.Equal(2, r.Usage.Data.Today.Requests);
        Assert.Equal("Bearer key-Groq", r.Api.Requests[0].Auth);
        Assert.Equal("Bearer key-Gemini", r.Api.Requests[1].Auth);
        Assert.False(r.Api.Requests[0].Body.TryGetProperty("max_tokens", out _));

        r.Settings.FreeAiFirst = false;
        Assert.StartsWith("api.openai.com:", (await r.Ask())!.Text);
    }

    [Fact]
    public async Task UsedUpAllowance_MovesOn_RestsTheModel_AndComesBackLater()
    {
        var r = new Rig(AiLlmProvider.Groq, AiLlmProvider.OpenAI);
        r.Api.Answer = (url, _) => url.Contains("groq") ? (429, "{\"error\":{\"message\":\"Rate limit reached\"}}") : null;
        Assert.StartsWith("api.openai.com:", (await r.Ask())!.Text);
        Assert.Equal(3, r.Api.Requests.Count(q => q.Url.Contains("groq")));     // each model has its own allowance
        await r.Ask();
        Assert.Equal(3, r.Api.Requests.Count(q => q.Url.Contains("groq")));     // resting: not asked again
        r.Api.Answer = null;
        r.Now = r.Now.AddMinutes(2);
        Assert.StartsWith("api.groq.com:", (await r.Ask())!.Text);
    }

    [Fact]
    public async Task SpendLimit_DoesNotStopFreeAi_ButTheRequestLimitDoes()
    {
        var r = new Rig(AiLlmProvider.OpenAI, AiLlmProvider.Gemini);
        r.Settings.FreeAiFirst = false;
        r.Settings.DailySpendLimitUsd = 0.000001m;
        Assert.StartsWith("generativelanguage", (await r.Ask())!.Text);
        r.Settings.DailyRequestLimit = 1;
        Assert.Null(await r.Ask());
        Assert.False(r.Router.IsAvailable);
    }

    [Fact]
    public async Task OpenRouter_OnlyEverUsesFreeModels()
    {
        var r = new Rig(AiLlmProvider.OpenRouter);
        r.Api.Answer = (url, model) => url.EndsWith("/models")
            ? (200, "{\"data\":[{\"id\":\"openai/gpt-6-sol\"},{\"id\":\"meta/llama:free\"}]}")
            : model == FreeAiCatalog.OpenRouterFree ? (404, "{}") : null;
        Assert.Equal("openrouter.ai:meta/llama:free", (await r.Ask())!.Text);
        Assert.All(r.Api.Requests.Where(q => q.Model.Length > 0), q => Assert.True(q.Model == "openrouter/free" || q.Model.EndsWith(":free")));
    }

    [Fact]
    public async Task Ollama_NeedsNoKey_IsOffByDefault_AndUsesOnlyModelsOnThisPc()
    {
        var r = new Rig();
        Assert.False(r.Router.IsAvailable);
        r.Settings.OllamaEnabled = true;
        r.Api.Answer = (url, _) => url.EndsWith("/models") ? (200, "{\"data\":[{\"id\":\"big:cloud\"},{\"id\":\"nomic-embed-text\"},{\"id\":\"qwen3:4b\"}]}") : null;
        Assert.Equal("127.0.0.1:qwen3:4b", (await r.Ask())!.Text);
        Assert.All(r.Api.Requests, q => Assert.Null(q.Auth));
    }

    [Fact]
    public async Task EveryService_AnswersAtItsOwnAddress_WithItsOwnKey()
    {
        var hosts = new HashSet<string>();
        foreach (var p in FreeAiCatalog.All)
        {
            var r = p.NeedsKey ? new Rig(p.Id) : new Rig();
            r.Settings.CloudflareAccountId = new string('a', 32);
            r.Settings.OllamaEnabled = p.Id == AiLlmProvider.Ollama;
            r.Settings.LmStudioEnabled = p.Id == AiLlmProvider.LmStudio;
            r.Api.Answer = (url, _) => url.EndsWith("/models") ? (200, "{\"data\":[{\"id\":\"small-model\"}]}") : null;
            Assert.NotNull(await r.Ask());
            Assert.StartsWith(p.Name, r.Router.LastUsed(LlmJob.Reply));
            Assert.NotNull(await r.Ask(LlmJob.Conversation));
            Assert.All(r.Api.Requests, q => Assert.Equal(p.NeedsKey ? "Bearer key-" + p.Id : null, q.Auth));
            Assert.All(r.Api.Requests, q => Assert.Equal(new Uri(p.BaseUrl).Host, new Uri(q.Url).Host));
            Assert.All(r.Api.Requests, q => Assert.DoesNotContain("{", q.Url));
            hosts.Add(new Uri(p.BaseUrl).Authority);
            Assert.False(r.Settings.KeyMayBeSentTo(p.Id, new Uri("https://example.com/v1")));
        }
        Assert.Equal(FreeAiCatalog.All.Count, hosts.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("../../evil")]
    [InlineData("not-an-account")]
    public void Cloudflare_WithoutAProperAccountId_IsNotUsed(string id)
    {
        var r = new Rig(AiLlmProvider.Cloudflare);
        r.Settings.CloudflareAccountId = id;
        Assert.False(r.Router.IsAvailable);
    }

    [Fact]
    public async Task Zai_NeverUsesAPaidModel_EvenWhenTheServiceListsThem()
    {
        var r = new Rig(AiLlmProvider.Zai);
        r.Api.Answer = (url, _) => url.EndsWith("/models") ? (200, "{\"data\":[{\"id\":\"glm-5.4\"},{\"id\":\"glm-5.3-flash\"}]}") : (404, "{}");
        Assert.Null(await r.Ask());
        Assert.All(r.Api.Requests.Where(q => q.Model.Length > 0), q => Assert.Contains(q.Model, new[] { "glm-4.7-flash", "glm-4.5-flash" }));
    }

    [Fact]
    public async Task AReply_StopsLookingForAnAi_WhenItHasTakenTooLong()
    {
        var r = new Rig(AiLlmProvider.Gemini, AiLlmProvider.OpenAI);
        r.Router.ReplyPatience = TimeSpan.Zero;
        Assert.Null(await r.Ask());
        Assert.NotNull(await r.Ask(LlmJob.Conversation));       // written ahead: no hurry
    }

    [Fact]
    public async Task RejectedKey_IsNotTriedAgain_UntilItChanges()
    {
        var r = new Rig(AiLlmProvider.Gemini);
        r.Api.Answer = (_, _) => (400, "[{\"error\":{\"message\":\"Please pass a valid API key.\"}}]");
        Assert.Null(await r.Ask());
        Assert.Null(await r.Ask());
        Assert.Single(r.Api.Requests);
        r.Api.Answer = null;
        r.Keys[AiLlmProvider.Gemini] = "better";
        Assert.NotNull(await r.Ask());
    }

    [Fact]
    public async Task RetiredModelsAndUnknownOptions_AreWorkedAround_AndThinkingIsNotSpoken()
    {
        var r = new Rig(AiLlmProvider.Gemini);
        r.Api.Answer = (url, model) => url.EndsWith("/models") ? (200, "{\"data\":[{\"id\":\"models/gemini-9-flash\"},{\"id\":\"models/gemini-9-pro\"}]}")
            : model == "gemini-9-flash" ? (200, Reply("<think>hmm</think> Ten-four.")) : (404, "{}");
        Assert.Equal("Ten-four.", (await r.Ask())!.Text);
        Assert.Equal("Google Gemini gemini-9-flash", r.Router.LastUsed(LlmJob.Reply));

        var o = new Rig(AiLlmProvider.Groq);
        int n = 0;
        o.Api.Answer = (_, _) => n++ == 0 ? (400, "{\"error\":{\"message\":\"reasoning_effort is not supported\"}}") : null;
        Assert.NotNull(await o.Ask());
        Assert.Equal(o.Api.Requests[0].Model, o.Api.Requests[1].Model);
        Assert.False(o.Api.Requests[1].Body.TryGetProperty("reasoning_effort", out _));
    }

    [Fact]
    public async Task PlayerKeyingUp_StopsTheRequest_WithoutAskingAPaidAiInstead()
    {
        var r = new Rig(AiLlmProvider.Groq, AiLlmProvider.OpenAI);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => r.Ask(ct: cts.Token));
        Assert.Empty(r.Api.Requests);
        Assert.True(r.Router.Free.First(f => f.Provider.Id == AiLlmProvider.Groq).IsAvailable);
    }

    [Fact]
    public void OldSettingsFiles_KeepTheirMeaning()
    {
        // Providers are saved as numbers: new ones may only be added at the end.
        Assert.Equal((3, 4, 5), ((int)AiLlmProvider.DeepSeek, (int)AiLlmProvider.ElevenLabs, (int)AiLlmProvider.Gemini));
        var s = JsonSerializer.Deserialize<AiSettings>("{\"GlobalAiEnabled\":true}")!;
        Assert.True(s.FreeAiFirst);
        Assert.False(s.OllamaEnabled);
    }

    [Theory]
    [InlineData("gpt-6-luna", LlmJobKind.Reply, "none")]
    [InlineData("gpt-6.2-sol", LlmJobKind.Reply, "low")]
    [InlineData("gpt-5-mini", LlmJobKind.Reply, "minimal")]
    [InlineData("gpt-6-luna", LlmJobKind.Conversation, "low")]
    public void ReasoningEffort_FitsTheModel(string model, LlmJobKind job, string effort)
    {
        Assert.True(AiModelCatalog.IsReasoningModel(model));
        Assert.Equal(effort, AiModelCatalog.ReasoningEffort(model, job));
    }

    [Fact]
    public void EveryCharactersVoice_IsOneOpenAiAccepts()
    {
        string[] speech = { "alloy", "ash", "ballad", "coral", "echo", "fable", "onyx", "nova", "sage", "shimmer", "verse", "marin", "cedar" };
        foreach (var t in PersonalityCatalog.CreateDefaultRoster())
        {
            Assert.Contains(AiModelCatalog.OpenAiVoice(t.VoiceId), speech);
            Assert.DoesNotContain(AiModelCatalog.RealtimeVoice(t.VoiceId), new[] { "fable", "onyx", "nova" });
        }
    }
}
