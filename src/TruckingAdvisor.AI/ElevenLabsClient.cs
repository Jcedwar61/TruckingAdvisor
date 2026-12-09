using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using TruckingAdvisor.Shared.Enums;
using TruckingAdvisor.Shared.Interfaces;

namespace TruckingAdvisor.AI;

/// <summary>
/// ElevenLabs text-to-speech with the player's own key (stored encrypted, like the OpenAI key).
/// Returns MP3 bytes, or null on any failure so the radio falls back to a free voice.
/// The key only ever goes to api.elevenlabs.io over https; it is never sent anywhere else.
/// </summary>
public sealed class ElevenLabsClient : ITextToSpeech
{
    public const string BaseUrl = "https://api.elevenlabs.io";

    /// <summary>Built-in cautious estimate (USD per million characters) for the daily spend limit.</summary>
    public const decimal DefaultPricePerMillionChars = 300m;

    private readonly HttpClient _http;
    private readonly AiSettings _settings;
    private readonly AiUsageTracker _usage;
    private readonly Func<string?> _key;

    /// <summary>Last error, safe to show in the UI (never contains the key).</summary>
    public string? LastError { get; private set; }

    public ElevenLabsClient(AiSettings settings, AiUsageTracker usage, Func<string?>? key = null, HttpMessageHandler? handler = null)
    {
        _settings = settings;
        _usage = usage;
        _key = key ?? (() => ApiKeyStore.LoadNamed(ApiKeyStore.ElevenLabsKeyName));
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = Timeout.InfiniteTimeSpan; // per-call timeout below
    }

    public static decimal EffectivePrice(AiSettings s) =>
        s.ElevenLabsPricePerMillionChars > 0 ? s.ElevenLabsPricePerMillionChars : DefaultPricePerMillionChars;

    /// <summary>Can speak with the saved key, regardless of the chosen engine (so the voice test works before Save).</summary>
    private bool Ready =>
        _settings.GlobalAiEnabled &&
        !_usage.IsOverLimit(_settings) &&
        !string.IsNullOrWhiteSpace(_key());

    bool ITextToSpeech.IsAvailable => Ready && _settings.VoiceEngine == VoiceEngine.ElevenLabs;

    public async Task<byte[]?> SynthesizeAsync(string text, string voiceId, CancellationToken cancellationToken)
    {
        if (!Ready || string.IsNullOrWhiteSpace(text)) return null;
        string voice = string.IsNullOrWhiteSpace(_settings.ElevenLabsVoiceId) ? "JBFqnCBsd6RMkjVDRZzb" : _settings.ElevenLabsVoiceId.Trim();
        string model = string.IsNullOrWhiteSpace(_settings.ElevenLabsModelId) ? "eleven_flash_v2_5" : _settings.ElevenLabsModelId.Trim();
        string? key = _key();
        if (string.IsNullOrWhiteSpace(key)) { LastError = "No ElevenLabs key saved."; return null; }

        decimal perMillion = EffectivePrice(_settings);
        using var reservation = _usage.TryReserve(_settings, text.Length * perMillion / 1_000_000m);
        if (reservation is null) { LastError = "The daily AI spend or request limit is reached, so the voice wasn't made."; return null; }

        var body = new { text, model_id = model };
        using var req = new HttpRequestMessage(HttpMethod.Post,
            $"{BaseUrl}/v1/text-to-speech/{Uri.EscapeDataString(voice)}?output_format=mp3_44100_128")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("audio/mpeg"));
        req.Headers.Add("xi-api-key", key);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, _settings.RequestTimeoutSeconds)));
        try
        {
            using var resp = await _http.SendAsync(req, timeout.Token);
            if (!resp.IsSuccessStatusCode)
            {
                // The body can echo account details; keep only the status code.
                LastError = $"ElevenLabs voice request failed ({(int)resp.StatusCode}).";
                return null;
            }
            var bytes = await resp.Content.ReadAsByteArrayAsync(timeout.Token);
            if (bytes.Length == 0) { LastError = "ElevenLabs returned no audio."; return null; }
            _usage.RecordSpeech(text.Length, perMillion, reservation);
            return bytes;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            LastError = "ElevenLabs voice request failed or timed out.";
            return null;
        }
    }
}
