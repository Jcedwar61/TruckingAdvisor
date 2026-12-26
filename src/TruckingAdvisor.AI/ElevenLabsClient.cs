using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using TruckingAdvisor.Shared.Diagnostics;
using TruckingAdvisor.Shared.Enums;
using TruckingAdvisor.Shared.Interfaces;

namespace TruckingAdvisor.AI;

/// <summary>One voice on the player's ElevenLabs account (premade voices and any they added).</summary>
public sealed record ElevenVoice(string Id, string Name, string Category, string Gender, string Accent, string Age, string UseCase);

/// <summary>What Settings shows after checking the key.</summary>
public sealed record ElevenLabsAccount(int Voices, long CharactersUsed, long CharacterLimit, DateTimeOffset? ResetsAt, string Tier);

/// <summary>
/// ElevenLabs voices for the truckers, dispatch and the co-driver.
/// - The key is the player's own, stored with DPAPI, and only ever sent to api.elevenlabs.io over https.
/// - No voice or model names to pick: every character is matched once to a voice on the account by gender and accent
///   (from their free neural voice), different characters get different voices where the account has enough, and the
///   choice is remembered so nobody's voice changes between sessions.
/// - Models come from a built-in list (fast Flash first; the most natural model first on Best quality); a model or
///   voice ElevenLabs rejects is skipped. Any failure returns null so the free voices speak that line instead.
/// </summary>
public sealed class ElevenLabsClient
{
    public const string ApiBase = "https://api.elevenlabs.io";
    /// <summary>Flash: lowest latency and half the credits, ideal for radio. Multilingual v2: the most natural.</summary>
    public static readonly string[] FastModels = { "eleven_flash_v2_5", "eleven_turbo_v2_5", "eleven_multilingual_v2" };
    public static readonly string[] BestModels = { "eleven_multilingual_v2", "eleven_flash_v2_5", "eleven_turbo_v2_5" };

    private static readonly string[] FemaleNeural =
        { "Aria", "Ava", "Emma", "Michelle", "Jenny", "Ana", "Sonia", "Libby", "Maisie", "Natasha", "Molly" };
    private static readonly HashSet<string> FemaleIds = new(StringComparer.OrdinalIgnoreCase) { "nova", "sage", "shimmer", "jenny", "sonia" };

    private readonly HttpClient _http;
    private readonly AiSettings _settings;
    private readonly AiUsageTracker? _usage;
    private readonly Func<string?> _key;
    private readonly string? _mapPath;
    private readonly object _lock = new();
    private readonly HashSet<string> _badModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _badVoices = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);
    private List<ElevenVoice>? _voices;
    private DateTime _voicesFetched = DateTime.MinValue;
    private DateTime _pausedUntil = DateTime.MinValue;
    private string? _keyWhenRejected;

    /// <summary>The last problem, in words a player understands (null when the last line worked).</summary>
    public string? LastError { get; private set; }
    public string LastModel { get; private set; } = "";
    /// <summary>A notice for the player when ElevenLabs stops working (quota, bad key); the app throttles it.</summary>
    public event Action<string>? Problem;

    public ElevenLabsClient(AiSettings settings, AiUsageTracker? usage = null, Func<string?>? key = null,
        HttpMessageHandler? handler = null, string? voiceMapPath = null)
    {
        _settings = settings;
        _usage = usage;
        _key = key ?? (() => ApiKeyStore.Load(AiLlmProvider.ElevenLabs));
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(20);
        _mapPath = voiceMapPath;
        LoadMap();
    }

    public static string DefaultMapPath => Path.Combine(ApiKeyStore.DefaultDirectory, "elevenlabs-voices.json");

    public bool HasKey => !string.IsNullOrWhiteSpace(_key());

    /// <summary>Which ElevenLabs voice each character has (character key → voice id). For Settings and tests.</summary>
    public IReadOnlyDictionary<string, string> Assignments { get { lock (_lock) return new Dictionary<string, string>(_map); } }

    // ---- Speaking ----

    /// <summary>Safety alerts and urgent calls don't wait longer than this for ElevenLabs; a free voice speaks instead.</summary>
    public TimeSpan UrgentTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// MP3 for one line in this character's voice, or null (no key, paused after an error, every model/voice
    /// rejected); the caller then uses a free voice. <paramref name="item"/>.Speaker keeps characters apart.
    /// </summary>
    public async Task<byte[]?> SynthesizeAsync(AudioItem item, string defaultNeuralVoice, CancellationToken ct)
    {
        if (item.Priority < AudioPriority.High) return await SynthesizeCoreAsync(item, defaultNeuralVoice, ct);
        using var urgent = CancellationTokenSource.CreateLinkedTokenSource(ct);
        urgent.CancelAfter(UrgentTimeout);
        try { return await SynthesizeCoreAsync(item, defaultNeuralVoice, urgent.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Fail("ElevenLabs was too slow for an urgent call; a free voice said it.", TimeSpan.FromSeconds(10));
            return null;
        }
    }

    private async Task<byte[]?> SynthesizeCoreAsync(AudioItem item, string defaultNeuralVoice, CancellationToken ct)
    {
        string? key = _key();
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(item.Text)) return null;
        lock (_lock)
        {
            if (_keyWhenRejected is not null && _keyWhenRejected == key) return null;   // wait for a new key
            if (DateTime.UtcNow < _pausedUntil) return null;
        }
        string neural = item.NeuralVoice ?? defaultNeuralVoice;
        string character = CharacterKey(item, neural);
        bool female = IsFemale(item.VoiceId, neural);
        string accent = AccentOf(neural);

        for (int attempt = 0; attempt < 6; attempt++)   // a few skipped models/voices, then give the line to the free voices
        {
            string? voiceId = await VoiceForAsync(character, female, accent, key, ct);
            if (voiceId is null) return null;
            string? model = Models().FirstOrDefault();
            if (model is null) { Fail("None of the ElevenLabs voice models worked for this key.", TimeSpan.FromMinutes(10)); return null; }

            var body = new
            {
                text = item.Text,
                model_id = model,
                voice_settings = new { stability = 0.45, similarity_boost = 0.75, style = 0.0, use_speaker_boost = true }
            };
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"{ApiBase}/v1/text-to-speech/{Uri.EscapeDataString(voiceId)}?output_format=mp3_44100_128")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };
            req.Headers.Add("xi-api-key", key);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("audio/mpeg"));

            HttpResponseMessage resp;
            try { resp = await _http.SendAsync(req, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                AppLog.Warn($"ElevenLabs unreachable: {ex.GetType().Name}: {ex.Message}");
                Fail(ex is TaskCanceledException ? "ElevenLabs didn't answer in time; free voices are speaking for now."
                    : "Can't reach ElevenLabs (no internet?); free voices are speaking for now.", TimeSpan.FromMinutes(1), notify: true);
                return null;
            }
            using (resp)
            {
                if (resp.IsSuccessStatusCode)
                {
                    byte[] audio = await resp.Content.ReadAsByteArrayAsync(ct);
                    if (audio.Length < 64) { Fail("ElevenLabs returned no audio.", TimeSpan.FromSeconds(30)); return null; }
                    LastModel = model;
                    LastError = null;
                    _usage?.RecordElevenLabs(item.Text.Length);
                    return audio;
                }
                var (status, message) = await ErrorOf(resp, ct);
                string all = $"{status} {message}".ToLowerInvariant();
                // "voice X is not fine-tuned for this model" names both: it's this voice, not the model, that's no good.
                bool aboutVoice = (all.Contains("voice") || all.Contains("library")) && !status.StartsWith("model", StringComparison.OrdinalIgnoreCase);
                switch ((int)resp.StatusCode)
                {
                    case 401 when all.Contains("quota") || all.Contains("credits"):
                    case 402 when !all.Contains("voice") && !all.Contains("library"):
                        Fail("Your ElevenLabs credits are used up for this month; free voices are speaking until they reset.", TimeSpan.FromMinutes(30), notify: true);
                        return null;
                    case 401 when all.Contains("unusual"):
                        Fail("ElevenLabs paused free-plan voice use on this connection (\"unusual activity\"). A paid ElevenLabs plan avoids this; free voices are speaking.", TimeSpan.FromHours(1), notify: true);
                        return null;
                    case 401:
                    case 403 when !all.Contains("voice") && !all.Contains("library"):
                        lock (_lock) _keyWhenRejected = key;
                        Fail("ElevenLabs rejected the key. Check it in Settings > ElevenLabs; free voices are speaking.", TimeSpan.Zero, notify: true);
                        return null;
                    case 429:
                        Fail("ElevenLabs is busy (too many requests); free voices are speaking for a moment.", TimeSpan.FromSeconds(20), notify: true);
                        return null;
                    case 400 or 404 or 422 when all.Contains("model") && !aboutVoice:
                        lock (_lock) _badModels.Add(model);
                        AppLog.Warn($"ElevenLabs model {model} rejected: {message}");
                        continue;                                                   // next model, same line
                    case 400 or 402 or 403 or 404 or 422 when aboutVoice:
                        ForgetVoice(voiceId);
                        AppLog.Warn($"ElevenLabs voice {voiceId} can't be used: {message}");
                        continue;                                                   // another voice for this character
                    default:
                        Fail($"ElevenLabs error {(int)resp.StatusCode}: {message}", TimeSpan.FromMinutes(1));
                        return null;
                }
            }
        }
        return null;
    }

    private IEnumerable<string> Models()
    {
        var list = _settings.Quality == AiQuality.Best ? BestModels : FastModels;
        lock (_lock) return list.Where(m => !_badModels.Contains(m)).ToList();
    }

    private void Fail(string message, TimeSpan pause, bool notify = false)
    {
        bool first;
        lock (_lock)
        {
            first = LastError != message;
            LastError = message;
            if (pause > TimeSpan.Zero) _pausedUntil = DateTime.UtcNow + pause;
        }
        AppLog.Warn("ElevenLabs: " + message);
        if (notify && first) Problem?.Invoke(message);
    }

    private static async Task<(string Status, string Message)> ErrorOf(HttpResponseMessage resp, CancellationToken ct)
    {
        string text = "";
        try { text = await resp.Content.ReadAsStringAsync(ct); } catch { }
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("detail", out var d))
            {
                if (d.ValueKind == JsonValueKind.Object)
                    return (Str(d, "status") ?? Str(d, "code") ?? "", Str(d, "message") ?? d.ToString());
                if (d.ValueKind == JsonValueKind.String) return ("", d.GetString() ?? "");
                return ("", d.ToString());   // validation errors: a list
            }
        }
        catch (JsonException) { }
        return ("", text.Length > 200 ? text[..200] : text);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // ---- Who sounds like whom ----

    /// <summary>A stable key for a character: their radio handle, else their voice spec (the co-driver).</summary>
    public static string CharacterKey(AudioItem item, string neuralVoice) =>
        !string.IsNullOrWhiteSpace(item.Speaker) ? item.Speaker!.Trim()
        : item.Channel == "advisor" ? "Co-driver"
        : $"{item.VoiceId}|{neuralVoice}";

    public static bool IsFemale(string? voiceId, string neuralVoice)
    {
        string name = neuralVoice.Split('|')[0];
        if (FemaleNeural.Any(f => name.Contains("-" + f + "Neural", StringComparison.OrdinalIgnoreCase))) return true;
        return name.Length == 0 && voiceId is not null && FemaleIds.Contains(voiceId);
    }

    /// <summary>ElevenLabs accent label for a neural voice locale (en-GB → british, ...). American by default.</summary>
    public static string AccentOf(string neuralVoice)
    {
        string name = neuralVoice.Split('|')[0];
        return name.Length >= 5 ? name[..5].ToLowerInvariant() switch
        {
            "en-gb" => "british",
            "en-au" => "australian",
            "en-ie" => "irish",
            "en-nz" => "australian",
            _ => "american"
        } : "american";
    }

    private async Task<string?> VoiceForAsync(string character, bool female, string accent, string key, CancellationToken ct)
    {
        var voices = await VoicesAsync(key, ct);
        if (voices is null || voices.Count == 0) return null;
        lock (_lock)
        {
            var usable = voices.Where(v => !_badVoices.Contains(v.Id)).ToList();
            if (usable.Count == 0) { LastError = "None of the voices on your ElevenLabs account can be used with this plan."; return null; }
            if (_map.TryGetValue(character, out var id) && usable.Any(v => v.Id == id)) return id;
            var chosen = Pick(usable, female, accent, character, _map.Values);
            var copy = new Dictionary<string, string>(_map, StringComparer.OrdinalIgnoreCase) { [character] = chosen.Id };
            _map = copy;
            SaveMap(copy);
            return chosen.Id;
        }
    }

    /// <summary>
    /// The best voice for a character: right gender, then right accent, then the least used so far (nobody shares
    /// while there are enough), then premade (works on every plan), then a stable choice by name, so the same account always gives the same cast.
    /// </summary>
    public static ElevenVoice Pick(IReadOnlyList<ElevenVoice> voices, bool female, string accent, string character, IEnumerable<string> taken)
    {
        string want = female ? "female" : "male";
        var counts = taken.GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count());
        int h = Math.Abs(character.Aggregate(17, (a, c) => unchecked(a * 31 + char.ToLowerInvariant(c))) % 9973);
        return voices
            .OrderByDescending(v => v.Gender.Equals(want, StringComparison.OrdinalIgnoreCase) ? 2 : v.Gender.Length == 0 ? 1 : 0)
            .ThenByDescending(v => v.Accent.Contains(accent, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(v => counts.TryGetValue(v.Id, out var n) ? n : 0)
            .ThenByDescending(v => v.Category.Equals("premade", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(v => (StableHash(v.Id) + h) % 9973)
            .First();
    }

    private static int StableHash(string s) => Math.Abs(s.Aggregate(23, (a, c) => unchecked(a * 37 + c)) % 9973);

    private void ForgetVoice(string voiceId)
    {
        lock (_lock)
        {
            _badVoices.Add(voiceId);
            var copy = _map.Where(kv => kv.Value != voiceId).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            _map = copy;
            SaveMap(copy);
        }
    }

    /// <summary>Forget every character's voice so they're matched again (Settings > ElevenLabs > Reassign voices).</summary>
    public void ResetAssignments()
    {
        lock (_lock)
        {
            _map = new(StringComparer.OrdinalIgnoreCase);
            _badVoices.Clear();
            _badModels.Clear();
            _voices = null;
            SaveMap(_map);
        }
    }

    // ---- Account ----

    private async Task<List<ElevenVoice>?> VoicesAsync(string key, CancellationToken ct)
    {
        lock (_lock)
            if (_voices is not null && DateTime.UtcNow - _voicesFetched < TimeSpan.FromHours(6)) return _voices;
        var fetched = await FetchVoicesAsync(key, ct);
        if (fetched is null) { lock (_lock) return _voices; }
        lock (_lock) { _voices = fetched; _voicesFetched = DateTime.UtcNow; }
        return fetched;
    }

    private async Task<List<ElevenVoice>?> FetchVoicesAsync(string key, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{ApiBase}/v1/voices");
        req.Headers.Add("xi-api-key", key);
        try
        {
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var (_, message) = await ErrorOf(resp, ct);
                if (resp.StatusCode == HttpStatusCode.Unauthorized)
                {
                    lock (_lock) _keyWhenRejected = key;
                    Fail("ElevenLabs rejected the key. Check it in Settings > ElevenLabs; free voices are speaking.", TimeSpan.Zero, notify: true);
                }
                else Fail($"Couldn't list your ElevenLabs voices ({(int)resp.StatusCode} {message}).", TimeSpan.FromMinutes(1));
                return null;
            }
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var list = new List<ElevenVoice>();
            if (doc.RootElement.TryGetProperty("voices", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var v in arr.EnumerateArray())
                {
                    string? id = Str(v, "voice_id");
                    if (string.IsNullOrEmpty(id)) continue;
                    v.TryGetProperty("labels", out var labels);
                    string L(string n) => labels.ValueKind == JsonValueKind.Object ? Str(labels, n) ?? "" : "";
                    list.Add(new ElevenVoice(id, Str(v, "name") ?? id, Str(v, "category") ?? "", L("gender"), L("accent"), L("age"), L("use_case")));
                }
            return list;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            AppLog.Warn($"ElevenLabs voices: {ex.GetType().Name}: {ex.Message}");
            Fail("Can't reach ElevenLabs (no internet?); free voices are speaking for now.", TimeSpan.FromMinutes(1));
            return null;
        }
    }

    /// <summary>Settings > Check key: does the key work, how many voices, how much of the month's characters are left.</summary>
    public async Task<(ElevenLabsAccount? Account, string Message)> CheckAsync(CancellationToken ct = default)
    {
        string? key = _key();
        if (string.IsNullOrWhiteSpace(key)) return (null, "No ElevenLabs key saved.");
        lock (_lock) { _keyWhenRejected = null; _pausedUntil = DateTime.MinValue; LastError = null; _voices = null; _badModels.Clear(); _badVoices.Clear(); }
        var voices = await VoicesAsync(key, ct);
        if (voices is null) return (null, LastError ?? "Couldn't reach ElevenLabs.");
        long used = 0, limit = 0;
        DateTimeOffset? reset = null;
        string tier = "";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{ApiBase}/v1/user/subscription");
            req.Headers.Add("xi-api-key", key);
            using var resp = await _http.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var r = doc.RootElement;
                if (r.TryGetProperty("character_count", out var c) && c.TryGetInt64(out var cv)) used = cv;
                if (r.TryGetProperty("character_limit", out var l) && l.TryGetInt64(out var lv)) limit = lv;
                if (r.TryGetProperty("next_character_count_reset_unix", out var n) && n.TryGetInt64(out var nv) && nv > 0)
                    reset = DateTimeOffset.FromUnixTimeSeconds(nv);
                tier = Str(r, "tier") ?? "";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { AppLog.Warn($"ElevenLabs subscription: {ex.GetType().Name}: {ex.Message}"); }
        var account = new ElevenLabsAccount(voices.Count, used, limit, reset, tier);
        string quota = limit > 0
            ? $" {used:N0} of {limit:N0} characters used this month" + (reset is { } r2 ? $" (resets {r2.ToLocalTime():MMM d})." : ".")
            : "";
        return (account, $"Key works: {voices.Count} voices on your account.{quota}");
    }

    // ---- The remembered cast ----

    private void LoadMap()
    {
        if (_mapPath is null || !File.Exists(_mapPath)) return;
        try
        {
            var m = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_mapPath));
            if (m is not null) _map = new Dictionary<string, string>(m, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) { AppLog.Warn($"ElevenLabs voice list unreadable, starting fresh: {ex.Message}"); }
    }

    private void SaveMap(Dictionary<string, string> map)
    {
        if (_mapPath is null) return;
        try { AtomicFile.Write(_mapPath, JsonSerializer.SerializeToUtf8Bytes(map, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { AppLog.Warn($"Couldn't save the ElevenLabs voice list: {ex.Message}"); }
    }
}
