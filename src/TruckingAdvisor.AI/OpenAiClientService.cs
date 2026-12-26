using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using TruckingAdvisor.Shared.Interfaces;

namespace TruckingAdvisor.AI;

/// <summary>
/// OpenAI client for the CB radio's modular pipeline: speech-to-text -> chat -> text-to-speech.
///
/// - Uses plain HTTPS so models can be swapped in settings without code changes.
/// - Every call has a timeout and returns null on failure (the radio then falls back to offline
///   lines), so AI problems never block telemetry or safety warnings.
/// - Usage is recorded for every call; calls stop once the daily limit is reached.
/// - The API key is read from DPAPI storage on demand and never logged.
/// </summary>
public sealed class OpenAiClientService : ILlmClient, ISpeechToText, ITextToSpeech
{
    private readonly HttpClient _http;
    private readonly AiSettings _settings;
    private readonly AiUsageTracker _usage;
    private readonly Func<string?> _apiKeyProvider;

    /// <summary>Last error, safe to show in the UI (never contains the key).</summary>
    public string? LastError { get; private set; }

    public OpenAiClientService(AiSettings settings, AiUsageTracker usage, Func<string?>? apiKeyProvider = null, HttpMessageHandler? handler = null)
    {
        _settings = settings;
        _usage = usage;
        _apiKeyProvider = apiKeyProvider ?? (() => ApiKeyStore.Load(settings.Provider));
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = Timeout.InfiniteTimeSpan; // per-call timeouts below
    }

    public AiSettings Settings => _settings;
    /// <summary>Recognition hints (CB slang, handles, cities) for transcription.</summary>
    public Func<string>? SpeechPromptProvider { get; set; }
    public AiUsageTracker Usage => _usage;

    public bool IsAvailable =>
        _settings.GlobalAiEnabled &&
        _settings.Provider != AiLlmProvider.Offline &&
        KeyMayGoTo(ChatEndpoint) &&
        !_usage.IsOverLimit(_settings) &&
        !string.IsNullOrWhiteSpace(_apiKeyProvider());

    bool ISpeechToText.IsAvailable => IsAvailable && _settings.MicrophoneEnabled && KeyMayGoTo($"{BaseUrl}/audio/transcriptions");
    bool ITextToSpeech.IsAvailable => IsAvailable && !SpeechEnded && _settings.VoiceEngine == TruckingAdvisor.Shared.Enums.VoiceEngine.OpenAI && KeyMayGoTo($"{BaseUrl}/audio/speech");

    private string BaseUrl => _settings.ApiBaseUrl.TrimEnd('/');

    private string ChatEndpoint =>
        _settings.Provider == AiLlmProvider.OpenAICompatible && !string.IsNullOrWhiteSpace(_settings.CustomChatEndpoint)
            ? _settings.CustomChatEndpoint
            : $"{BaseUrl}/chat/completions";

    /// <summary>
    /// The key loaded for <see cref="AiSettings.Provider"/> is only sent to the host it was set up for, over https
    /// (http only to this PC). E.g. an OpenAI-compatible key with a custom chat endpoint never goes to ApiBaseUrl
    /// for model lists, transcription or voices, and a DeepSeek key never goes to api.openai.com.
    /// </summary>
    private bool KeyMayGoTo(string url) => _settings.KeyMayBeSentTo(_settings.Provider, AiSettings.TryUri(url));

    private const string LimitReached = "Daily AI limit reached (requests or estimated spend).";

    // ---- Model choice: built-in lists, first usable model wins, rejected models are skipped ----

    private readonly HashSet<string> _unusable = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _available;   // from GET /models; null = unknown (don't filter)
    private List<(string Id, long Created)> _listed = new();
    private readonly HashSet<(string Model, string Option)> _noOption = new();   // options a model refused
    private readonly object _modelLock = new();

    /// <summary>Models on the built-in list that haven't been rejected, best first.</summary>
    public IReadOnlyList<string> Candidates(IReadOnlyList<string> list)
    {
        lock (_modelLock)
        {
            var usable = list.Where(m => !_unusable.Contains(m) && (_available is null || _available.Contains(m))).ToList();
            // If everything was filtered out, try the whole list again rather than give up.
            return usable.Count > 0 ? usable : list.Where(m => !_unusable.Contains(m)).DefaultIfEmpty(list[^1]).ToList();
        }
    }

    /// <summary>
    /// True once OpenAI has refused every speech model (it ends them on 2027-01-06): the free voices speak then, without
    /// a doomed request before each line.
    /// </summary>
    public bool SpeechEnded { get { lock (_modelLock) return AiModelCatalog.Speech.All(_unusable.Contains); } }

    private void MarkUnusable(string model, string why)
    {
        lock (_modelLock) _unusable.Add(model);
        TruckingAdvisor.Shared.Diagnostics.AppLog.Warn($"OpenAI model {model} skipped: {why}");
    }

    /// <summary>
    /// Asks OpenAI which models this key can use, so the built-in lists skip the rest straight away.
    /// Fills in the working model names for display. Safe to call any time; failures are ignored.
    /// </summary>
    public async Task RefreshModelsAsync(CancellationToken ct = default)
    {
        if (!IsAvailable || !KeyMayGoTo($"{BaseUrl}/models")) return;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/models");
            var (resp, _) = await SendRawAsync(req, ct);
            if (resp is null) return;
            using (resp)
            using (var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct))
            {
                var listed = doc.RootElement.GetProperty("data").EnumerateArray()
                    .Select(m => (Id: m.GetProperty("id").GetString() ?? "",
                                  Created: m.TryGetProperty("created", out var c) && c.TryGetInt64(out long t) ? t : 0L))
                    .Where(m => m.Id.Length > 0).ToList();
                lock (_modelLock)
                {
                    _available = new HashSet<string>(listed.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
                    _listed = listed;
                }
            }
            ApplyResolvedModels();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            TruckingAdvisor.Shared.Diagnostics.AppLog.Warn($"Couldn't list OpenAI models: {ex.Message}");
        }
    }

    /// <summary>
    /// Chat models for a job, best first: the built-in list (filtered to what the account has), plus newer models the
    /// account lists that aren't on it (conversations put those first: the newest full-size model writes best).
    /// </summary>
    public IReadOnlyList<string> ChatCandidates(LlmJobKind job)
    {
        var list = job == LlmJobKind.Conversation ? AiModelCatalog.Conversation : AiModelCatalog.Chat(_settings.Quality);
        var known = Candidates(list);
        List<(string, long)> listed;
        lock (_modelLock) listed = _listed.ToList();
        var newer = AiModelCatalog.Discover(listed, "gpt-", AiModelCatalog.Conversation.Concat(AiModelCatalog.Chat(AiQuality.Best))
            .Concat(AiModelCatalog.Chat(AiQuality.Economy)).Concat(AiModelCatalog.Chat(AiQuality.Balanced)).ToList(), job);
        lock (_modelLock) newer = newer.Where(m => !_unusable.Contains(m)).ToList();
        // Only models released after the ones we know go first; an older one the account still lists stays a backup.
        long newestKnown = listed.Where(m => known.Contains(m.Item1, StringComparer.OrdinalIgnoreCase)).Select(m => m.Item2).DefaultIfEmpty(0).Max();
        var first = job == LlmJobKind.Conversation
            ? newer.Where(id => listed.Any(m => m.Item1 == id && m.Item2 > newestKnown)).ToList() : new List<string>();
        return first.Concat(known).Concat(newer).Distinct().ToList();
    }

    /// <summary>Puts the model each job will use into the settings (shown in the UI, read by the realtime client).</summary>
    public void ApplyResolvedModels()
    {
        _settings.ChatModel = ChatCandidates(LlmJobKind.Reply)[0];
        _settings.SpeechToTextModel = Candidates(AiModelCatalog.Transcription)[0];
        _settings.TextToSpeechModel = Candidates(AiModelCatalog.Speech)[0];
        _settings.RealtimeModel = Candidates(AiModelCatalog.Realtime)[0];
    }

    public Task<LlmResult?> CompleteAsync(string systemPrompt, string userPrompt, int maxOutputTokens, CancellationToken cancellationToken) =>
        CompleteAsync(systemPrompt, userPrompt, maxOutputTokens, LlmJobKind.Reply, cancellationToken);

    /// <summary>The model used for the last request of each job (for display).</summary>
    public string LastModel(LlmJobKind job) => job == LlmJobKind.Conversation ? _lastConvoModel : _settings.ChatModel;
    private string _lastConvoModel = "";

    private DateTime _lastListTry = DateTime.MinValue;

    public async Task<LlmResult?> CompleteAsync(string systemPrompt, string userPrompt, int maxOutputTokens, LlmJobKind job, CancellationToken cancellationToken)
    {
        var (result, noModel) = await CompleteOnceAsync(systemPrompt, userPrompt, maxOutputTokens, job, cancellationToken);
        if (result is not null || !noModel || DateTime.UtcNow - _lastListTry < TimeSpan.FromMinutes(5)) return result;
        // Every built-in model was refused (retired since this version): ask which ones the key has now, then try those.
        _lastListTry = DateTime.UtcNow;
        await RefreshModelsAsync(cancellationToken);
        return (await CompleteOnceAsync(systemPrompt, userPrompt, maxOutputTokens, job, cancellationToken)).Result;
    }

    private async Task<(LlmResult? Result, bool NoModel)> CompleteOnceAsync(string systemPrompt, string userPrompt, int maxOutputTokens, LlmJobKind job, CancellationToken cancellationToken)
    {
        if (!IsAvailable) return (null, false);

        foreach (var model in ChatCandidates(job))
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                bool reasoning = AiModelCatalog.IsReasoningModel(model);
                // Reasoning models count their thinking in this budget; give them room so the reply isn't cut off.
                int budget = reasoning ? Math.Max(600, maxOutputTokens * 6) : Math.Max(16, maxOutputTokens);

                // Every attempt is a billable request: re-check the limit and reserve it (with a worst-case cost for
                // this model) before sending, so fallbacks and concurrent callers can't run past the cap.
                var (priceIn, priceOut) = AiModelCatalog.EffectiveChatPrice(_settings, model);
                decimal estimate = ((AiModelCatalog.EstimateTokens(systemPrompt) + AiModelCatalog.EstimateTokens(userPrompt)) * priceIn
                                    + budget * priceOut) / 1_000_000m;
                using var reservation = _usage.TryReserve(_settings, estimate);
                if (reservation is null) { LastError = LimitReached; return (null, false); }

                var body = new Dictionary<string, object>
                {
                    ["model"] = model,
                    ["max_completion_tokens"] = budget,
                    ["messages"] = new object[]
                    {
                        new { role = "system", content = systemPrompt },
                        new { role = "user", content = userPrompt }
                    }
                };
                bool NoOption(string o) { lock (_modelLock) return _noOption.Contains((model, o)); }
                // Unknown newer models may not take our first choice: "low" is the one they all have.
                string effort = NoOption("effort:best") ? "low" : AiModelCatalog.ReasoningEffort(model, job);
                if (reasoning && !NoOption("reasoning_effort")) body["reasoning_effort"] = effort;
                if (NoOption("max_completion_tokens")) body["max_tokens"] = body["max_completion_tokens"];
                if (NoOption("max_completion_tokens")) body.Remove("max_completion_tokens");

                using var req = new HttpRequestMessage(HttpMethod.Post, ChatEndpoint)
                {
                    Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
                };
                var (resp, modelProblem) = await SendRawAsync(req, cancellationToken, reservation);
                if (resp is null)
                {
                    if (modelProblem is not null)
                    {
                        // An optional setting this model doesn't take: drop it and ask the same model again.
                        string? option = new[] { "reasoning_effort", "max_completion_tokens", "temperature" }
                            .FirstOrDefault(o => modelProblem.Contains(o, StringComparison.OrdinalIgnoreCase) && !NoOption(o));
                        if (option == "reasoning_effort" && effort != "low") option = "effort:best";
                        if (option is not null) { lock (_modelLock) _noOption.Add((model, option)); continue; }
                        MarkUnusable(model, modelProblem);
                        goto nextModel;
                    }
                    return (null, false); // key, credit, network: another model won't help
                }
                using (resp)
                {
                    try
                    {
                        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                        var root = doc.RootElement;
                        string text = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
                        int input = 0, output = 0;
                        if (root.TryGetProperty("usage", out var u))
                        {
                            if (u.TryGetProperty("prompt_tokens", out var pt)) input = pt.GetInt32();
                            if (u.TryGetProperty("completion_tokens", out var ctk)) output = ctk.GetInt32();
                        }
                        _usage.RecordChat(_settings, input, output, model, reservation); // priced for the model that answered
                        text = text.Trim();
                        if (text.Length == 0)
                        {
                            // Spent its whole budget thinking: try the next model rather than go silent.
                            MarkUnusable(model, "empty reply");
                            goto nextModel;
                        }
                        if (job == LlmJobKind.Conversation) _lastConvoModel = model; else _settings.ChatModel = model;
                        return (new LlmResult(text, new LlmUsage(input, output)), false);
                    }
                    catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException or JsonException)
                    {
                        reservation.CommitEstimate(); // answered (so likely billed) but unreadable: count the estimate
                        LastError = "Unexpected chat response format.";
                        return (null, false);
                    }
                }
            }
        nextModel:;
        }
        LastError = "None of the built-in chat models worked for this API key.";
        return (null, true);
    }

    public async Task<string?> TranscribeAsync(byte[] wavAudio, CancellationToken cancellationToken)
    {
        if (!IsAvailable || wavAudio.Length < 64 || !KeyMayGoTo($"{BaseUrl}/audio/transcriptions")) return null;
        double seconds = WavDurationSeconds(wavAudio);
        foreach (var model in Candidates(AiModelCatalog.Transcription))
        {
            // Billable: check the limit and reserve before each attempt.
            using var reservation = _usage.TryReserve(_settings,
                (decimal)(Math.Max(seconds, 1.0) / 60.0) * AiModelCatalog.EffectiveTranscriptionPrice(_settings, model));
            if (reservation is null) { LastError = LimitReached; return null; }
            using var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(wavAudio);
            file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            form.Add(file, "file", "ptt.wav");
            form.Add(new StringContent(model), "model");
            form.Add(new StringContent("json"), "response_format");
            form.Add(new StringContent("en"), "language");
            // Bias recognition toward CB slang and the names the player is likely to say.
            form.Add(new StringContent(SpeechPromptProvider?.Invoke()
                ?? "CB radio trucker talk: breaker one-nine, ten-four, copy, handle, rig, hammer down, bear, Jake brake."), "prompt");

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/audio/transcriptions") { Content = form };
            var (resp, modelProblem) = await SendRawAsync(req, cancellationToken, reservation);
            if (resp is null)
            {
                if (modelProblem is not null) { MarkUnusable(model, modelProblem); continue; }
                return null;
            }
            using (resp)
            {
                try
                {
                    using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                    _usage.RecordSpeechToText(_settings, seconds, model, reservation);
                    _settings.SpeechToTextModel = model;
                    return doc.RootElement.TryGetProperty("text", out var t) ? t.GetString()?.Trim() : null;
                }
                catch (JsonException) { LastError = "Unexpected transcription response."; return null; }
            }
        }
        return null;
    }

    public async Task<byte[]?> SynthesizeAsync(string text, string voiceId, CancellationToken cancellationToken)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(text) || !KeyMayGoTo($"{BaseUrl}/audio/speech")) return null;
        if (SpeechEnded) { LastError = "OpenAI has ended the voices this app used. Pick another voice engine in Settings > Voices."; return null; }
        foreach (var model in Candidates(AiModelCatalog.Speech))
        {
            string voice = AiModelCatalog.OpenAiVoice(voiceId);
            if (model == "tts-1" && !AiModelCatalog.ClassicVoices.Contains(voice)) voice = "onyx";
            // MP3: compact and always complete (streamed WAV can arrive with an unfinished header).
            var body = new { model, input = text, voice, response_format = "mp3" };
            using var reservation = _usage.TryReserve(_settings, text.Length * AiModelCatalog.EffectiveSpeechPrice(_settings, model) / 1_000_000m);
            if (reservation is null) { LastError = LimitReached; return null; }
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/audio/speech")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };
            try
            {
                var (resp, modelProblem) = await SendRawAsync(req, cancellationToken, reservation);
                if (resp is null)
                {
                    if (modelProblem is not null) { MarkUnusable(model, modelProblem); continue; }
                    return null;
                }
                using (resp)
                {
                    var bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken);
                    _usage.RecordTextToSpeech(_settings, text.Length, model, reservation);
                    _settings.TextToSpeechModel = model;
                    return bytes;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                LastError = "Voice request failed or timed out.";
                return null;
            }
        }
        return null;
    }

    /// <summary>
    /// Sends a request. On failure returns null and, if the failure is about the model itself
    /// (not found, not enabled for this account, retired, unsupported option), a short reason.
    /// </summary>
    private async Task<(HttpResponseMessage? Response, string? ModelProblem)> SendRawAsync(HttpRequestMessage req, CancellationToken ct,
        AiUsageTracker.Reservation? reservation = null)
    {
        if (!_settings.KeyMayBeSentTo(_settings.Provider, req.RequestUri))
        {
            // Never send a key to a host it wasn't set up for, or over plain http to another machine.
            LastError = "This API key isn't set up for that address (or the address isn't https), so it wasn't sent.";
            return (null, null);
        }
        string? key = _apiKeyProvider();
        if (string.IsNullOrWhiteSpace(key)) { LastError = "No API key saved."; return (null, null); }
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, _settings.RequestTimeoutSeconds)));
        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // Timed out: the provider may still finish (and bill) it, so charge the estimate.
            if (ex is TaskCanceledException) reservation?.CommitEstimate();
            // The player keyed up: that's not a failure, and no other AI should be asked instead.
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            LastError = ex is TaskCanceledException ? "AI request timed out." : "AI request failed (network).";
            return (null, null);
        }
        if (resp.IsSuccessStatusCode) { LastError = null; return (resp, null); }

        string errorText = "";
        try { errorText = await resp.Content.ReadAsStringAsync(ct); } catch { }
        int status = (int)resp.StatusCode;
        resp.Dispose();
        string? modelProblem = IsModelProblem(status, errorText) ? $"{status} {Short(errorText)}" : null;
        LastError = status switch
        {
            401 => "OpenAI rejected the API key (401).",
            429 => "Rate limited or out of credit (429).",
            _ when modelProblem is not null => null, // handled by moving to the next model
            _ => $"AI request failed ({status})."
        };
        return (null, modelProblem);
    }

    /// <summary>True when OpenAI is saying "this model can't be used" (so another model might work).</summary>
    public static bool IsModelProblem(int status, string body)
    {
        if (status is 401 or 429 or >= 500) return false;
        string b = body.ToLowerInvariant();
        if (status == 404) return true;
        return b.Contains("model_not_found") || b.Contains("model not exist") || b.Contains("does not exist") || b.Contains("do not have access to") ||
               b.Contains("does not have access to model") || b.Contains("unsupported_model") || b.Contains("not supported with this model") ||
               b.Contains("unsupported_parameter") || b.Contains("unsupported_value") || b.Contains("\"param\": \"model\"") ||
               b.Contains("\"param\":\"model\"") || b.Contains("deprecated") || b.Contains("has been retired");
    }

    private static string Short(string s)
    {
        s = s.Replace('\n', ' ').Trim();
        return s.Length > 160 ? s[..160] : s;
    }

    /// <summary>Duration of a PCM WAV from its header; 0 if it can't be read.</summary>
    public static double WavDurationSeconds(byte[] wav)
    {
        if (wav.Length < 44 || Encoding.ASCII.GetString(wav, 0, 4) != "RIFF") return 0;
        int byteRate = BitConverter.ToInt32(wav, 28);
        return byteRate > 0 ? Math.Max(0, wav.Length - 44) / (double)byteRate : 0;
    }
}
