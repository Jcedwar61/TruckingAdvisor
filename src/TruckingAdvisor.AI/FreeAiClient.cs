using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TruckingAdvisor.Shared.Diagnostics;
using TruckingAdvisor.Shared.Interfaces;

namespace TruckingAdvisor.AI;

/// <summary>A free AI service the player can use instead of (or next to) OpenAI and DeepSeek.</summary>
/// <param name="Reply">Models for quick answers, best first.</param>
/// <param name="Conversation">Models for the truckers' own conversations, best writer first.</param>
/// <param name="KeyPage">Where the player gets a key ("" = no key needed).</param>
public sealed record FreeAiProvider(AiLlmProvider Id, string Name, string BaseUrl, string KeyPage, string About,
    IReadOnlyList<string> Reply, IReadOnlyList<string> Conversation)
{
    /// <summary>False for the ones that run on this PC.</summary>
    public bool NeedsKey => KeyPage.Length > 0;
}

/// <summary>
/// The free AI services, all with an OpenAI-compatible chat API. Checked 2026-12-26; left out on purpose: Cerebras (now
/// a 30-day trial credit), Mistral (its free keys are refused with 402 until billing is switched on), GitHub Models
/// (retired 2026-07-30), Hugging Face (free accounts no longer get credits) and Ollama's cloud (tiny allowance).
/// The free allowances are the services' own and change often, so no numbers are shown as fact in the app.
/// </summary>
public static class FreeAiCatalog
{
    public const string OpenRouterFree = "openrouter/free";

    public static readonly IReadOnlyList<FreeAiProvider> All = new[]
    {
        new FreeAiProvider(AiLlmProvider.Gemini, "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", "aistudio.google.com/apikey",
            "Best all-round free choice. Free with a Google account, no card. Don't switch on billing for that key's project, or Google charges for it. Google may use free-tier messages to improve its products.",
            new[] { "gemini-flash-lite-latest", "gemini-3.5-flash-lite", "gemini-3.1-flash-lite", "gemini-flash-latest" },
            new[] { "gemini-flash-latest", "gemini-3.8-flash", "gemini-3.6-flash", "gemini-3.5-flash-lite", "gemini-flash-lite-latest" }),
        new FreeAiProvider(AiLlmProvider.Groq, "Groq", "https://api.groq.com/openai/v1", "console.groq.com/keys",
            "The quickest answers. Free plan, no card; the daily allowance is small, so it pairs well with another free service.",
            new[] { "openai/gpt-oss-20b", "openai/gpt-oss-120b", "qwen/qwen3.8-27b" },
            new[] { "openai/gpt-oss-120b", "qwen/qwen3.8-27b", "openai/gpt-oss-20b" }),
        new FreeAiProvider(AiLlmProvider.Cloudflare, "Cloudflare Workers AI", "https://api.cloudflare.com/client/v4/accounts/{account}/ai/v1", "dash.cloudflare.com/profile/api-tokens",
            "A daily allowance that is reset every night. Needs a free account, an API token with \"Workers AI\" permission, and your account ID (shown on the Workers AI page). On Cloudflare's paid Workers plan, use beyond the allowance is billed.",
            new[] { "@cf/openai/gpt-oss-20b", "@cf/google/gemma-4-26b-a4b-it", "@cf/qwen/qwen3-30b-a3b-fp8", "@cf/meta/llama-3.1-8b-instruct-fp8" },
            new[] { "@cf/openai/gpt-oss-120b", "@cf/google/gemma-4-26b-a4b-it", "@cf/meta/llama-3.3-70b-instruct-fp8-fast", "@cf/openai/gpt-oss-20b" }),
        new FreeAiProvider(AiLlmProvider.Nvidia, "NVIDIA", "https://integrate.api.nvidia.com/v1", "build.nvidia.com",
            "Free with an NVIDIA developer account. NVIDIA offers it for trying models out, so it can be busy or change without notice.",
            new[] { "openai/gpt-oss-20b", "nvidia/nemotron-3.5-lightning-30b-a3b", "google/gemma-4-31b-it" },
            new[] { "google/gemma-4-31b-it", "nvidia/nemotron-3-super-120b-a12b", "openai/gpt-oss-20b" }),
        new FreeAiProvider(AiLlmProvider.Zai, "Z.ai", "https://api.z.ai/api/paas/v4", "z.ai/manage-apikey/apikey-list",
            "The GLM Flash models are free; only those are ever used. The service is run by a Chinese company, if that matters to you.",
            new[] { "glm-4.7-flash", "glm-4.5-flash" }, new[] { "glm-4.7-flash", "glm-4.5-flash" }),
        new FreeAiProvider(AiLlmProvider.Cohere, "Cohere", "https://api.cohere.ai/compatibility/v1", "dashboard.cohere.com/api-keys",
            "Use the free trial key, not a production key (those are billed). About 1,000 answers a month, for personal use.",
            new[] { "command-r7b-12-2024", "command-r-08-2024", "command-a-03-2025" },
            new[] { "command-a-03-2025", "command-r-plus-08-2024", "command-r-08-2024" }),
        new FreeAiProvider(AiLlmProvider.SambaNova, "SambaNova", "https://api.sambanova.ai/v1", "cloud.sambanova.ai/apis",
            "Quick, but only a couple of dozen answers a day: good as a backup. Don't add a payment method there, or it starts charging.",
            new[] { "gpt-oss-120b", "gemma-4-31B-it" }, new[] { "gemma-4-31B-it", "gpt-oss-120b" }),
        new FreeAiProvider(AiLlmProvider.OpenRouter, "OpenRouter", "https://openrouter.ai/api/v1", "openrouter.ai/keys",
            "Picks any free model that is available right now, so quality and speed vary. Only free models are ever used, even if your account has credit.",
            new[] { OpenRouterFree }, new[] { OpenRouterFree }),
        new FreeAiProvider(AiLlmProvider.Ollama, "Ollama (on this PC)", "http://127.0.0.1:11434/v1", "",
            "No key, no limits, nothing leaves this PC. Install Ollama from ollama.com and download a model there first. It shares your graphics card with the game, so use a small model.",
            Array.Empty<string>(), Array.Empty<string>()),
        new FreeAiProvider(AiLlmProvider.LmStudio, "LM Studio (on this PC)", "http://127.0.0.1:1234/v1", "",
            "Like Ollama: no key, nothing leaves this PC. Install it from lmstudio.ai, download a model, and start its local server (Developer page).",
            Array.Empty<string>(), Array.Empty<string>()),
    };

    public static FreeAiProvider? Find(AiLlmProvider id) => All.FirstOrDefault(p => p.Id == id);
}

/// <summary>
/// Chat with one free AI service. Requests count towards the daily request limit but cost nothing, so the spend limit
/// doesn't stop them. A model that is out of its free allowance rests for a while and the next one is tried; a model
/// the service no longer has is skipped. Returns null on any failure so the next AI (then the offline lines) answers.
/// </summary>
public sealed class FreeAiClient
{
    private readonly HttpClient _http;
    private readonly AiSettings _settings;
    private readonly AiUsageTracker _usage;
    private readonly Func<string?> _key;
    private readonly Func<DateTime> _now;
    private readonly object _lock = new();
    private readonly HashSet<string> _gone = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _noEffort = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime Until, int Times)> _resting = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _listed = new();
    private DateTime _listedAt = DateTime.MinValue;
    private DateTime _pausedUntil = DateTime.MinValue;
    private string? _rejectedKey;

    public FreeAiProvider Provider { get; }
    public string? LastError { get; private set; }
    public string LastModel { get; private set; } = "";

    public FreeAiClient(FreeAiProvider provider, AiSettings settings, AiUsageTracker usage, Func<string?>? key = null,
        HttpMessageHandler? handler = null, Func<DateTime>? now = null)
    {
        Provider = provider;
        _settings = settings;
        _usage = usage;
        _key = key ?? (() => ApiKeyStore.Load(provider.Id));
        _now = now ?? (() => DateTime.UtcNow);
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = Timeout.InfiniteTimeSpan; // per-call timeouts below
    }

    public static IReadOnlyList<FreeAiClient> CreateAll(AiSettings settings, AiUsageTracker usage) =>
        FreeAiCatalog.All.Select(p => new FreeAiClient(p, settings, usage)).ToList();

    /// <summary>The player has set this service up (a key is saved, or Ollama is switched on).</summary>
    public bool IsSetUp => Provider.Id switch
    {
        AiLlmProvider.Ollama => _settings.OllamaEnabled,
        AiLlmProvider.LmStudio => _settings.LmStudioEnabled,
        AiLlmProvider.Cloudflare => BaseUrl is not null && !string.IsNullOrWhiteSpace(_key()),
        _ => !string.IsNullOrWhiteSpace(_key())
    };

    /// <summary>The service's address; null while Cloudflare's account id is missing or isn't one.</summary>
    private string? BaseUrl => Provider.Id != AiLlmProvider.Cloudflare ? Provider.BaseUrl
        : Regex.IsMatch(_settings.CloudflareAccountId ?? "", "^[0-9a-fA-F]{32}$") ? Provider.BaseUrl.Replace("{account}", _settings.CloudflareAccountId) : null;

    public bool IsAvailable
    {
        get
        {
            if (!_settings.GlobalAiEnabled || !_settings.KeyMayBeSentTo(Provider.Id, AiSettings.TryUri(Provider.BaseUrl))) return false;
            var now = _now();
            lock (_lock)
            {
                if (now < _pausedUntil) return false;
                // Every model is out of its allowance: don't even try until the first one is back.
                var all = Provider.Reply.Where(m => !_gone.Contains(m)).ToList();
                if (all.Count > 0 && all.All(m => _resting.TryGetValue(m, out var r) && now < r.Until)) return false;
            }
            if (!IsSetUp || (Provider.NeedsKey && _key() == _rejectedKey)) return false;
            return !_usage.IsOverRequestLimit(_settings);
        }
    }

    /// <summary>Forget earlier problems (a new key was saved, or the player pressed Check).</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _gone.Clear();
            _resting.Clear();
            _listed = new();
            _listedAt = _pausedUntil = DateTime.MinValue;
            _rejectedKey = null;
        }
        LastError = null;
    }

    /// <summary>A model this service may use: never a paid one on OpenRouter, never one that can't chat.</summary>
    private bool Usable(string id) => Provider.Id switch
    {
        AiLlmProvider.OpenRouter => id == FreeAiCatalog.OpenRouterFree || id.EndsWith(":free", StringComparison.OrdinalIgnoreCase),
        // Ollama's "-cloud" models run on Ollama's servers, not on this PC as promised.
        AiLlmProvider.Ollama => !id.Contains("cloud", StringComparison.OrdinalIgnoreCase) && !NotChat.IsMatch(id),
        AiLlmProvider.LmStudio => !NotChat.IsMatch(id),
        // Services that also sell models: never anything but the free ones on the built-in list.
        AiLlmProvider.Zai or AiLlmProvider.Cloudflare or AiLlmProvider.SambaNova => Provider.Reply.Concat(Provider.Conversation).Contains(id),
        AiLlmProvider.Cohere => id.StartsWith("command", StringComparison.OrdinalIgnoreCase) && !NotChat.IsMatch(id),
        AiLlmProvider.Nvidia => Regex.IsMatch(id, "^(openai|google/gemma|meta/llama|qwen|nvidia/nemotron)", RegexOptions.IgnoreCase) && !NotChat.IsMatch(id),
        AiLlmProvider.Gemini => Regex.IsMatch(id, @"^gemini-[\d.]+-flash(-lite)?$"),
        _ => !NotChat.IsMatch(id)
    };

    private static readonly Regex NotChat = new("embed|whisper|tts|orpheus|guard|rerank|ocr|vision|image|compound|translat|arabic|safety|reward|parse|omni|-vl|coder?\\b|340b|550b", RegexOptions.IgnoreCase);

    /// <summary>Models to try now, best first: the built-in ones, then others the service listed.</summary>
    public IReadOnlyList<string> Candidates(LlmJobKind job)
    {
        var now = _now();
        lock (_lock)
            return (job == LlmJobKind.Conversation ? Provider.Conversation : Provider.Reply)
                .Concat(_listed.Where(Usable)).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(m => !_gone.Contains(m) && !(_resting.TryGetValue(m, out var r) && now < r.Until)).ToList();
    }

    public async Task<LlmResult?> CompleteAsync(string systemPrompt, string userPrompt, int maxOutputTokens, LlmJobKind job, CancellationToken ct)
    {
        if (!IsAvailable) return null;
        // Try the built-in models; if none is left (or there are none: Ollama), ask the service what it has.
        for (int round = 0; round < 2; round++)
        {
            var models = Candidates(job);
            if (models.Count == 0 && !await ListModelsAsync(ct)) return null;
            foreach (var model in Candidates(job).Take(5))
            {
                var (result, stop) = await AskAsync(model, systemPrompt, userPrompt, maxOutputTokens, job, ct);
                if (result is not null || stop) return result;
            }
            // Only ask for the list when the built-in models are gone for good, not when they're resting or said nothing.
            lock (_lock) if ((job == LlmJobKind.Conversation ? Provider.Conversation : Provider.Reply).Any(m => !_gone.Contains(m))) return null;
        }
        LastError ??= $"None of {Provider.Name}'s free models answered.";
        return null;
    }

    /// <summary>One request. Stop = another model of this service won't help (key, network, limit).</summary>
    private async Task<(LlmResult? Result, bool Stop)> AskAsync(string model, string systemPrompt, string userPrompt, int maxOutputTokens, LlmJobKind job, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var reservation = _usage.TryReserveFree(_settings);
            if (reservation is null) { LastError = "Daily AI request limit reached."; return (null, true); }

            // No token cap: these models think first, and a cap would cut the answer off before it starts.
            // The length the player chose is applied to the text instead (see Trim).
            var body = new Dictionary<string, object>
            {
                ["model"] = model,
                ["messages"] = new object[] { new { role = "system", content = systemPrompt }, new { role = "user", content = userPrompt } }
            };
            // Ask for as little thinking as the service allows; a model that refuses the option is asked without it.
            bool effort = Provider.Id is not (AiLlmProvider.OpenRouter or AiLlmProvider.Cohere);
            lock (_lock) effort &= !_noEffort.Contains(model);
            if (effort && Provider.Id == AiLlmProvider.Zai) body["thinking"] = new { type = "disabled" };
            else if (effort) body["reasoning_effort"] = Provider.NeedsKey ? "low" : "none";

            var (status, text, retryAfter, error) = await SendAsync(HttpMethod.Post, "chat/completions", JsonSerializer.Serialize(body),
                !Provider.NeedsKey ? 40 /* the first answer loads the model */ : Math.Max(5, _settings.RequestTimeoutSeconds) * (job == LlmJobKind.Conversation ? 2 : 1), ct);
            if (error is not null)
            {
                LastError = error;
                Pause(TimeSpan.FromMinutes(1));
                return (null, true);
            }
            if (status == 200)
            {
                if (Read(text) is not { } answer) { LastError = $"Unexpected answer from {Provider.Name}."; return (null, false); }
                _usage.RecordChatPriced(answer.Usage.InputTokens, answer.Usage.OutputTokens, 0m, 0m, reservation);
                if (answer.Text.Length == 0) { LastError = $"{Provider.Name} gave an empty answer."; return (null, false); }
                lock (_lock) _resting.Remove(model);
                LastModel = model;
                LastError = null;
                return (job == LlmJobKind.Reply ? answer with { Text = Trim(answer.Text, maxOutputTokens) } : answer, false);
            }

            string low = text.ToLowerInvariant();
            if (status == 401 || low.Contains("api key") || low.Contains("api_key_invalid"))
            {
                lock (_lock) _rejectedKey = _key();
                LastError = $"{Provider.Name} rejected the key. Check it in Settings > Free AI.";
                AppLog.Warn(LastError);
                return (null, true);
            }
            if (status is 400 or 422 && effort && !low.Contains("location is not supported")) { lock (_lock) _noEffort.Add(model); continue; }
            if (low.Contains("location is not supported"))
            {
                LastError = $"{Provider.Name} isn't available in your country.";
                Pause(TimeSpan.FromHours(6));
                return (null, true);
            }
            if (status == 402)
            {
                LastError = $"{Provider.Name} says this account has no free use left (402).";
                Pause(TimeSpan.FromHours(1));
                return (null, true);
            }
            if (status is 429 or 413 or >= 500)
            {
                Rest(model, retryAfter);
                LastError = status == 429 ? $"{Provider.Name}'s free allowance is used up for the moment." : $"{Provider.Name} is having trouble ({status}).";
                return (null, false);
            }
            // Anything else is about this model: retired, renamed, or not open to this key.
            lock (_lock) _gone.Add(model);
            LastError = $"{Provider.Name} refused {model} ({status}).";
            AppLog.Warn(LastError);
            return (null, false);
        }
        return (null, false);
    }

    /// <summary>Settings > Check: asks for one short line and says how it went.</summary>
    public async Task<string> CheckAsync(CancellationToken ct = default)
    {
        Reset();
        if (Provider.Id == AiLlmProvider.Cloudflare && BaseUrl is null) return "Cloudflare also needs your account ID (32 letters and digits).";
        if (!IsSetUp) return Provider.NeedsKey ? "No key saved." : $"{Provider.Name} is switched off.";
        if (!_settings.GlobalAiEnabled) return $"Set up. Tick \"Enable AI\" and press Save to use {Provider.Name}.";
        var r = await CompleteAsync("You are a trucker on a CB radio. Answer in one short sentence.", "Radio check, how do I sound?", 60, LlmJobKind.Reply, ct);
        return r is null ? LastError ?? $"{Provider.Name} didn't answer." : $"Works, using {LastModel}: \"{r.Text}\"";
    }

    private async Task<bool> ListModelsAsync(CancellationToken ct)
    {
        if (_now() - _listedAt < TimeSpan.FromMinutes(5)) return false;
        _listedAt = _now();
        var (status, text, _, error) = await SendAsync(HttpMethod.Get, "models", null, 10, ct);
        if (error is not null || status != 200)
        {
            LastError = error ?? $"{Provider.Name} didn't list its models ({status}).";
            if (!Provider.NeedsKey) { LastError = $"{Provider.Name} isn't running."; _listedAt = _now().AddMinutes(-4); }
            return false;
        }
        try
        {
            using var doc = JsonDocument.Parse(text);
            var ids = doc.RootElement.GetProperty("data").EnumerateArray()
                .Select(m => (m.GetProperty("id").GetString() ?? "").Replace("models/", ""))
                .Where(Usable).ToList();
            // Newest Gemini versions first; the others keep the service's order (Ollama: last used first).
            if (Provider.Id == AiLlmProvider.Gemini) ids = ids.OrderByDescending(i => i, StringComparer.OrdinalIgnoreCase).ToList();
            lock (_lock) _listed = ids;
            if (ids.Count == 0 && !Provider.NeedsKey) LastError = $"{Provider.Name} has no chat model yet. Download one there first.";
            return ids.Count > 0;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return false; }
    }

    /// <summary>Sends one request. Error is set (and status 0) when the service couldn't be reached.</summary>
    private async Task<(int Status, string Text, TimeSpan? RetryAfter, string? Error)> SendAsync(HttpMethod method, string path, string? json, int seconds, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, $"{BaseUrl}/{path}");
        if (json is not null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (Provider.NeedsKey) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key());
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            using var resp = await _http.SendAsync(req, timeout.Token);
            string text = await resp.Content.ReadAsStringAsync(timeout.Token);
            var after = resp.Headers.RetryAfter?.Delta ?? (resp.Headers.RetryAfter?.Date is { } d ? d - DateTimeOffset.UtcNow : null);
            return ((int)resp.StatusCode, text, after, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct); // the player keyed up: not a failure
            return (0, "", null, ex is OperationCanceledException ? $"{Provider.Name} timed out." : $"Can't reach {Provider.Name}.");
        }
    }

    private void Pause(TimeSpan time)
    {
        AppLog.Warn($"{LastError} Trying it again in {time.TotalMinutes:F0} min.");
        lock (_lock) _pausedUntil = _now() + time;
    }

    /// <summary>Rests a model for as long as the service asks, else 1, 2, 4... minutes (at most an hour).</summary>
    private void Rest(string model, TimeSpan? asked)
    {
        lock (_lock)
        {
            int times = _resting.TryGetValue(model, out var r) ? r.Times + 1 : 0;
            var wait = asked is { } a && a > TimeSpan.Zero ? a : TimeSpan.FromMinutes(Math.Min(60, Math.Pow(2, Math.Min(times, 6))));
            _resting[model] = (_now() + (wait > TimeSpan.FromHours(6) ? TimeSpan.FromHours(6) : wait), times);
        }
    }

    private static LlmResult? Read(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var message = root.GetProperty("choices")[0].GetProperty("message");
            string text = message.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString()! : "";
            // Some open models print their thinking first.
            text = Regex.Replace(text, @"<think>.*?(</think>|$)", "", RegexOptions.Singleline | RegexOptions.IgnoreCase).Trim();
            int input = 0, output = 0;
            if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
            {
                if (u.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt32(out int pi)) input = pi;
                if (u.TryGetProperty("completion_tokens", out var q) && q.TryGetInt32(out int qi)) output = qi;
            }
            return new LlmResult(text, new LlmUsage(input, output));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException) { return null; }
    }

    /// <summary>Keeps a rambling answer to about the length the player chose, ending on a whole sentence.</summary>
    private static string Trim(string text, int maxTokens)
    {
        int max = Math.Max(120, maxTokens * 5);
        if (text.Length <= max) return text;
        int cut = text.LastIndexOfAny(new[] { '.', '!', '?' }, max - 1);
        return cut > max / 3 ? text[..(cut + 1)] : text[..max].TrimEnd() + "...";
    }
}
