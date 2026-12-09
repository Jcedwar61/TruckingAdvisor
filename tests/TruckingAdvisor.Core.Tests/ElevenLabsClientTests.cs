using System.Net;
using System.Text;
using TruckingAdvisor.AI;
using TruckingAdvisor.Shared.Enums;
using TruckingAdvisor.Shared.Interfaces;
using Xunit;

namespace TruckingAdvisor.Core.Tests;

/// <summary>ElevenLabs voices: request shape, key handling, spend limit, and engine routing.</summary>
public class ElevenLabsClientTests
{
    private sealed class FakeElevenLabs : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Requests = new();
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string? LastBody;
        public string? LastKey;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            LastKey = request.Headers.TryGetValues("xi-api-key", out var v) ? v.FirstOrDefault() : null;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            if (Status != HttpStatusCode.OK)
                return new HttpResponseMessage(Status) { Content = new StringContent("{\"detail\":\"quota\"}") };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 0x49, 0x44, 0x33, 1, 2, 3 }) };
        }
    }

    [Fact]
    public async Task Synthesize_SendsKeyVoiceAndModel_AndRecordsSpend()
    {
        var api = new FakeElevenLabs();
        var s = new AiSettings { GlobalAiEnabled = true, VoiceEngine = VoiceEngine.ElevenLabs, ElevenLabsVoiceId = "voice/1" };
        var usage = new AiUsageTracker();
        var client = new ElevenLabsClient(s, usage, () => "xi-test-key", api);

        var audio = await client.SynthesizeAsync("Ten-four, driver.", "onyx", CancellationToken.None);

        Assert.NotNull(audio);
        Assert.Equal(6, audio!.Length);
        var req = Assert.Single(api.Requests);
        Assert.StartsWith("https://api.elevenlabs.io/v1/text-to-speech/voice%2F1", req.RequestUri!.ToString());
        Assert.Equal("xi-test-key", api.LastKey);
        Assert.Contains("\"model_id\":\"eleven_flash_v2_5\"", api.LastBody);
        Assert.True(usage.Data.Today.EstimatedCostUsd > 0);
    }

    [Fact]
    public async Task Failure_ReturnsNull_AndNeverShowsTheKey()
    {
        var api = new FakeElevenLabs { Status = HttpStatusCode.Unauthorized };
        var s = new AiSettings { GlobalAiEnabled = true, VoiceEngine = VoiceEngine.ElevenLabs };
        var client = new ElevenLabsClient(s, new AiUsageTracker(), () => "xi-secret-key", api);

        Assert.Null(await client.SynthesizeAsync("Hello", "x", CancellationToken.None));
        Assert.Contains("401", client.LastError);
        Assert.DoesNotContain("xi-secret-key", client.LastError);
    }

    [Fact]
    public async Task NoKey_OrOverLimit_SendsNothing()
    {
        var api = new FakeElevenLabs();
        var noKey = new ElevenLabsClient(new AiSettings { GlobalAiEnabled = true, VoiceEngine = VoiceEngine.ElevenLabs }, new AiUsageTracker(), () => null, api);
        Assert.Null(await noKey.SynthesizeAsync("Hello", "x", CancellationToken.None));

        var s = new AiSettings { GlobalAiEnabled = true, VoiceEngine = VoiceEngine.ElevenLabs, DailyRequestLimit = 1 };
        var usage = new AiUsageTracker();
        var client = new ElevenLabsClient(s, usage, () => "xi-test-key", api);
        Assert.NotNull(await client.SynthesizeAsync("First", "x", CancellationToken.None));
        Assert.Null(await client.SynthesizeAsync("Second", "x", CancellationToken.None));

        Assert.Single(api.Requests);
    }

    [Fact]
    public void Router_PicksTheEngineThatIsChosen()
    {
        var api = new FakeElevenLabs();
        var usage = new AiUsageTracker();
        var openAi = new OpenAiClientService(new AiSettings { GlobalAiEnabled = true, VoiceEngine = VoiceEngine.ElevenLabs }, usage, () => "sk-test", api);
        var eleven = new ElevenLabsClient(new AiSettings { GlobalAiEnabled = true, VoiceEngine = VoiceEngine.ElevenLabs }, usage, () => "xi-test-key", api);
        var router = new TextToSpeechRouter(openAi, eleven);

        Assert.True(router.IsAvailable);
        Assert.False(((ITextToSpeech)openAi).IsAvailable);   // OpenAI engine not chosen
        Assert.True(((ITextToSpeech)eleven).IsAvailable);

        var offEngine = new ElevenLabsClient(new AiSettings { GlobalAiEnabled = true, VoiceEngine = VoiceEngine.FreeNeural }, usage, () => "xi-test-key", api);
        Assert.False(((ITextToSpeech)offEngine).IsAvailable);
    }
}
