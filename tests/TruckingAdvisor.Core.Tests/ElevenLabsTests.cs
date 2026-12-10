using System.Net;
using System.Text;
using System.Text.Json;
using TruckingAdvisor.AI;
using TruckingAdvisor.Shared.Enums;
using TruckingAdvisor.Shared.Interfaces;
using Xunit;

namespace TruckingAdvisor.Core.Tests;

public class ElevenLabsTests
{
    private const string VoicesJson = """
    {"voices":[
      {"voice_id":"m-us-1","name":"Bill","category":"premade","labels":{"gender":"male","accent":"american","age":"old"}},
      {"voice_id":"m-us-2","name":"Brian","category":"premade","labels":{"gender":"male","accent":"american","age":"middle aged"}},
      {"voice_id":"m-us-clone","name":"My cowboy","category":"cloned","labels":{"gender":"male","accent":"american"}},
      {"voice_id":"m-gb","name":"George","category":"premade","labels":{"gender":"male","accent":"british"}},
      {"voice_id":"f-us","name":"Sarah","category":"premade","labels":{"gender":"female","accent":"american"}},
      {"voice_id":"f-gb","name":"Alice","category":"premade","labels":{"gender":"female","accent":"british"}}
    ]}
    """;

    private sealed class FakeEleven : HttpMessageHandler
    {
        public readonly List<(string Method, string Url, string? Key, JsonElement? Body)> Requests = new();
        /// <summary>(voice id, model) → status and error body; null = success.</summary>
        public Func<string, string, (HttpStatusCode, string)?>? Fail;
        public string? ValidKey = "el-key";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string url = request.RequestUri!.ToString();
            string? key = request.Headers.TryGetValues("xi-api-key", out var v) ? v.Single() : null;
            JsonElement? body = request.Content is null ? null : JsonDocument.Parse(await request.Content.ReadAsStringAsync(ct)).RootElement.Clone();
            lock (Requests) Requests.Add((request.Method.Method, url, key, body));
            if (key != ValidKey)
                return Json(HttpStatusCode.Unauthorized, """{"detail":{"status":"invalid_api_key","message":"Invalid API key"}}""");
            if (url.EndsWith("/v1/voices")) return Json(HttpStatusCode.OK, VoicesJson);
            if (url.EndsWith("/v1/user/subscription"))
                return Json(HttpStatusCode.OK, """{"tier":"starter","character_count":1234,"character_limit":30000,"next_character_count_reset_unix":1767225600}""");
            if (url.Contains("/v1/text-to-speech/"))
            {
                string voice = url.Split("/v1/text-to-speech/")[1].Split('?')[0];
                string model = body!.Value.GetProperty("model_id").GetString()!;
                if (Fail?.Invoke(voice, model) is { } f) return Json(f.Item1, f.Item2);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes($"MP3:{voice}:{model}".PadRight(200, '.'))) };
            }
            return Json(HttpStatusCode.NotFound, "{}");
        }

        private static HttpResponseMessage Json(HttpStatusCode code, string json) =>
            new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        public List<string> Spoken() { lock (Requests) return Requests.Where(r => r.Url.Contains("text-to-speech")).Select(r => r.Url).ToList(); }
    }

    private static (ElevenLabsClient Client, FakeEleven Api, AiUsageTracker Usage, AiSettings Settings) Make(string? key = "el-key", string? mapPath = null, FakeEleven? api = null)
    {
        api ??= new FakeEleven();
        var settings = new AiSettings();
        var usage = new AiUsageTracker();
        string? current = key;
        return (new ElevenLabsClient(settings, usage, () => current, api, mapPath), api, usage, settings);
    }

    private static AudioItem Line(string who, string neural, string? voiceId = "onyx", string channel = "cb") =>
        new($"This is {who}, ten-four.", AudioPriority.Normal, channel, true, VoiceId: voiceId, NeuralVoice: neural, Speaker: who);

    private static string VoiceOf(byte[]? audio) => Encoding.ASCII.GetString(audio!).Split(':')[1];

    [Fact]
    public async Task EachCharacter_GetsTheirOwnVoice_RightGenderAndAccent_PremadeFirst()
    {
        var (el, api, _, _) = Make();
        string red = VoiceOf(await el.SynthesizeAsync(Line("Big Red", "en-US-ChristopherNeural|-45%|-8Hz"), "", default));
        string hank = VoiceOf(await el.SynthesizeAsync(Line("Highway Hank", "en-US-GuyNeural|-46%|-6Hz"), "", default));
        string brit = VoiceOf(await el.SynthesizeAsync(Line("Lord Lorry", "en-GB-RyanNeural|-42%|-2Hz"), "", default));
        string dispatch = VoiceOf(await el.SynthesizeAsync(Line("Dispatch", "en-US-AriaNeural|-38%|+0Hz", "coral", "dispatcher"), "", default));
        string sonia = VoiceOf(await el.SynthesizeAsync(Line("Bayou Belle", "en-GB-SoniaNeural|-40%|+0Hz", "sonia"), "", default));

        Assert.StartsWith("m-us-", red);
        Assert.StartsWith("m-us-", hank);
        Assert.NotEqual(red, hank);                         // different truckers, different voices
        Assert.DoesNotContain("clone", red + hank);         // premade (works on every plan) before custom voices
        Assert.Equal("m-gb", brit);
        Assert.Equal("f-us", dispatch);
        Assert.Equal("f-gb", sonia);

        // Same character again: same voice, and the voice list is fetched once.
        Assert.Equal(red, VoiceOf(await el.SynthesizeAsync(Line("Big Red", "en-US-ChristopherNeural|-45%|-8Hz"), "", default)));
        Assert.Single(api.Requests, r => r.Url.EndsWith("/v1/voices"));
    }

    [Fact]
    public async Task Request_IsTheTextToSpeechCall_WithTheKeyHeader_AndTheFastModel()
    {
        var (el, api, usage, settings) = Make();
        var audio = await el.SynthesizeAsync(Line("Big Red", "en-US-ChristopherNeural|-45%|-8Hz"), "", default);
        Assert.NotNull(audio);
        var tts = api.Requests.Single(r => r.Url.Contains("text-to-speech"));
        Assert.Equal("POST", tts.Method);
        Assert.StartsWith("https://api.elevenlabs.io/v1/text-to-speech/", tts.Url);
        Assert.EndsWith("?output_format=mp3_44100_128", tts.Url);
        Assert.Equal("el-key", tts.Key);
        Assert.Equal("This is Big Red, ten-four.", tts.Body!.Value.GetProperty("text").GetString());
        Assert.Equal("eleven_flash_v2_5", tts.Body!.Value.GetProperty("model_id").GetString());
        Assert.True(tts.Body!.Value.GetProperty("voice_settings").GetProperty("use_speaker_boost").GetBoolean());
        Assert.Equal("eleven_flash_v2_5", el.LastModel);

        // Characters are counted, but never as AI requests or dollars (ElevenLabs bills its own credits).
        Assert.Equal("This is Big Red, ten-four.".Length, usage.Data.Today.ElevenLabsCharacters);
        Assert.Equal(0, usage.Data.Today.Requests);
        Assert.Equal(0m, usage.Data.Today.EstimatedCostUsd);

        settings.Quality = AiQuality.Best;
        await el.SynthesizeAsync(Line("Big Red", "en-US-ChristopherNeural|-45%|-8Hz"), "", default);
        Assert.Equal("eleven_multilingual_v2", el.LastModel);
    }

    [Fact]
    public async Task ARejectedModel_OrVoice_IsSkipped_AndTheLineStillSpeaks()
    {
        var api = new FakeEleven
        {
            Fail = (voice, model) =>
                model == "eleven_flash_v2_5" ? (HttpStatusCode.BadRequest, """{"detail":{"status":"model_not_found","message":"Model eleven_flash_v2_5 not available"}}""")
                : voice == "m-us-1" || voice == "m-us-2" ? (HttpStatusCode.PaymentRequired, """{"detail":{"status":"payment_required","message":"Free users cannot use library voices via the API"}}""")
                : null
        };
        var (el, _, _, _) = Make(api: api);
        var audio = await el.SynthesizeAsync(Line("Big Red", "en-US-ChristopherNeural|-45%|-8Hz"), "", default);
        Assert.NotNull(audio);
        Assert.Equal("eleven_turbo_v2_5", el.LastModel);    // next model in the built-in list
        Assert.Equal("m-us-clone", VoiceOf(audio));         // the only American man left that works
        Assert.Equal("m-us-clone", el.Assignments["Big Red"]);
    }

    [Fact]
    public async Task OutOfCredits_FallsBackToFreeVoices_TellsThePlayerOnce_AndStopsAsking()
    {
        var api = new FakeEleven { Fail = (_, _) => (HttpStatusCode.Unauthorized, """{"detail":{"status":"quota_exceeded","message":"This request exceeds your quota of 10000."}}""") };
        var (el, _, _, _) = Make(api: api);
        var problems = new List<string>();
        el.Problem += problems.Add;
        Assert.Null(await el.SynthesizeAsync(Line("Big Red", "en-US-ChristopherNeural"), "", default));
        Assert.Contains("credits", el.LastError);
        int calls = api.Spoken().Count;
        Assert.Null(await el.SynthesizeAsync(Line("Highway Hank", "en-US-GuyNeural"), "", default));
        Assert.Equal(calls, api.Spoken().Count);            // paused: no more requests while credits are out
        Assert.Single(problems);
    }

    [Fact]
    public async Task ABadKey_IsNotRetried_UntilTheKeyChanges_AndNoKeyMeansNoRequests()
    {
        var api = new FakeEleven();
        string? key = "wrong";
        var el = new ElevenLabsClient(new AiSettings(), null, () => key, api);
        Assert.Null(await el.SynthesizeAsync(Line("Big Red", "en-US-ChristopherNeural"), "", default));
        Assert.Contains("rejected the key", el.LastError);
        int before = api.Requests.Count;
        Assert.Null(await el.SynthesizeAsync(Line("Big Red", "en-US-ChristopherNeural"), "", default));
        Assert.Equal(before, api.Requests.Count);

        key = "el-key";                                      // the player saves the right key
        Assert.NotNull(await el.SynthesizeAsync(Line("Big Red", "en-US-ChristopherNeural"), "", default));

        key = null;
        int count = api.Requests.Count;
        Assert.Null(await el.SynthesizeAsync(Line("Big Red", "en-US-ChristopherNeural"), "", default));
        Assert.Equal(count, api.Requests.Count);
    }

    [Fact]
    public async Task TheCast_IsRemembered_BetweenSessions()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ta-el-" + Guid.NewGuid().ToString("N"));
        string map = Path.Combine(dir, "elevenlabs-voices.json");
        try
        {
            var (first, _, _, _) = Make(mapPath: map);
            string hank = VoiceOf(await first.SynthesizeAsync(Line("Highway Hank", "en-US-GuyNeural"), "", default));
            var (second, _, _, _) = Make(mapPath: map);
            Assert.Equal(hank, second.Assignments["Highway Hank"]);
            // Even if another trucker speaks first this time, Hank keeps his voice.
            await second.SynthesizeAsync(Line("Big Red", "en-US-ChristopherNeural"), "", default);
            Assert.Equal(hank, VoiceOf(await second.SynthesizeAsync(Line("Highway Hank", "en-US-GuyNeural"), "", default)));
            second.ResetAssignments();
            Assert.Empty(second.Assignments);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task CheckKey_ReportsVoicesAndMonthlyCharacters()
    {
        var (el, _, _, _) = Make();
        var (account, message) = await el.CheckAsync();
        Assert.Equal(6, account!.Voices);
        Assert.Equal(1234, account.CharactersUsed);
        Assert.Equal(30000, account.CharacterLimit);
        Assert.Contains("1,234 of 30,000 characters", message);

        var (none, noKey) = await Make(key: null).Client.CheckAsync();
        Assert.Null(none);
        Assert.Contains("No ElevenLabs key", noKey);
    }

    [Fact]
    public void TheKey_IsOnlyForElevenLabs()
    {
        var s = new AiSettings();
        Assert.Equal("api.elevenlabs.io", s.KeyEndpoint(AiLlmProvider.ElevenLabs)!.Host);
        Assert.True(s.KeyMayBeSentTo(AiLlmProvider.ElevenLabs, new Uri("https://api.elevenlabs.io/v1/voices")));
        Assert.False(s.KeyMayBeSentTo(AiLlmProvider.ElevenLabs, new Uri("https://api.openai.com/v1/audio/speech")));
        Assert.False(s.KeyMayBeSentTo(AiLlmProvider.OpenAI, new Uri("https://api.elevenlabs.io/v1/voices")));
    }

    [Theory]
    [InlineData("en-US-AriaNeural|-38%|+0Hz", null, true, "american")]
    [InlineData("en-GB-SoniaNeural|-40%|+0Hz", null, true, "british")]
    [InlineData("en-AU-WilliamNeural|-40%|+0Hz", "onyx", false, "australian")]
    [InlineData("en-IE-ConnorNeural", null, false, "irish")]
    [InlineData("", "nova", true, "american")]
    [InlineData("en-US-ChristopherNeural|-45%|-8Hz", "nova", false, "american")]   // the neural voice decides
    public void GenderAndAccent_ComeFromTheCharactersFreeVoice(string neural, string? voiceId, bool female, string accent)
    {
        Assert.Equal(female, ElevenLabsClient.IsFemale(voiceId, neural));
        Assert.Equal(accent, ElevenLabsClient.AccentOf(neural));
    }

    [Fact]
    public void ElevenLabs_IsAVoiceEngine_AndTheRadioSaysWhoIsSpeaking()
    {
        Assert.Equal(5, (int)VoiceEngine.ElevenLabs);
        var item = new AudioItem("hi", AudioPriority.Normal, Speaker: "Big Red");
        Assert.Equal("Big Red", ElevenLabsClient.CharacterKey(item, ""));
        Assert.Equal("Co-driver", ElevenLabsClient.CharacterKey(new AudioItem("hi", AudioPriority.Normal), ""));
    }
}
