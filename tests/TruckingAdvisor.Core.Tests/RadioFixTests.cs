using System.Diagnostics;
using System.Net;
using System.Text;
using TruckingAdvisor.AI;
using TruckingAdvisor.AI.Streaming;
using TruckingAdvisor.Shared.Enums;
using TruckingAdvisor.Shared.Interfaces;
using TruckingAdvisor.Shared.Models;
using Xunit;

namespace TruckingAdvisor.Core.Tests;

/// <summary>Regressions fixed in 3.11.0: stuck-radio timer, who answers, dispatcher repeats, ElevenLabs trouble.</summary>
public class RadioFixTests
{
    private sealed class Audio : IAudioPriorityManager
    {
        public readonly List<AudioItem> Items = new();
        public Func<AudioItem, Task>? Play;
        private TaskCompletionSource _stop = new();
        public bool IsRadioChannelBusy { get; set; }
        public void EnqueueAnnouncement(string t, AudioPriority p, string v = "advisor", bool fx = false) { }
        public void Enqueue(AudioItem i) { lock (Items) Items.Add(i); }
        public async Task EnqueueAndWaitAsync(AudioItem i, CancellationToken ct = default)
        {
            Enqueue(i);
            if (Play is not null) await Task.WhenAny(Play(i), _stop.Task).WaitAsync(ct);
        }
        public void SetChannelVolume(string c, float v) { }
        public void StopAll() { _stop.TrySetResult(); _stop = new(); }
    }

    private sealed class Llm : IJobLlmClient
    {
        public readonly List<string> System = new();
        private int _n;
        public bool IsAvailable => true;
        public string LastUsed(LlmJob j) => "";
        public Task<LlmResult?> CompleteAsync(string s, string u, int m, CancellationToken ct) => CompleteAsync(s, u, m, LlmJob.Reply, ct);
        public Task<LlmResult?> CompleteAsync(string s, string u, int m, LlmJob j, CancellationToken ct)
        {
            lock (System) System.Add(s);
            int k = Interlocked.Increment(ref _n);
            string r = j == LlmJob.Conversation
                ? $"{{\"lines\":[{{\"who\":\"Big Red\",\"text\":\"A{k} red one\"}},{{\"who\":\"Highway Hank\",\"text\":\"B{k} hank\"}},{{\"who\":\"Big Red\",\"text\":\"C{k} red two\"}}]}}"
                : "Ten-four.";
            return Task.FromResult<LlmResult?>(new LlmResult(r, new LlmUsage(1, 1)));
        }
    }

    private static CBRadioService Radio(Audio a, ILlmClient? l, List<TruckerPersonality>? roster = null, AiSettings? s = null, int seed = 1) =>
        new(roster ?? PersonalityCatalog.CreateDefaultRoster(), new VirtualCompanyProfile { PlayerHandle = "Ghost" }, a,
            () => new AtsTelemetrySnapshot(), s ?? new AiSettings(), l, random: new Random(seed)) { ReplyPause = (0, 0) };

    [Fact]
    public async Task ALongReply_IsNotTakenForAStuckRadio()
    {
        // The line is about 3 s long at the slowest voice's pace; the watchdog alone (0.4 s) would cut in.
        var a = new Audio { Play = _ => Task.Delay(900) };
        // Only one trucker, so nobody chimes in (and keeps the radio busy) right after the reply.
        var r = Radio(a, new Llm(), PersonalityCatalog.CreateDefaultRoster().Where(t => t.Handle == "Big Red").ToList());
        r.CallWatchdog = TimeSpan.FromMilliseconds(400);
        var notices = new List<string>();
        r.Notice += (_, n) => { lock (notices) notices.Add(n); };
        r.BeginPushToTalk();
        await r.EndPushToTalkAsync("Big Red, you there?");
        Assert.Empty(notices);
        Assert.Equal(CBRadioState.RadioIdle, r.CurrentState);
    }

    [Fact]
    public async Task AFinishedCallsTimer_DoesNotCutTheNextCall()
    {
        var a = new Audio();
        var r = Radio(a, new Llm());
        r.CallWatchdog = TimeSpan.FromMilliseconds(500);
        r.BeginPushToTalk();
        await r.EndPushToTalkAsync("hey");
        await Task.Delay(300);
        var speaking = new TaskCompletionSource();
        a.Play = _ => speaking.Task;                        // still talking until this test says otherwise
        var call = r.SendDispatchMessageAsync("fuel low", true);
        await Task.Delay(350);                              // past the first call's 500 ms
        Assert.False(call.IsCompleted);
        Assert.NotEqual(CBRadioState.RadioIdle, r.CurrentState);
        speaking.SetResult();
        await call;
    }

    [Fact]
    public async Task WhoeverCalledYou_AnswersYourReply()
    {
        for (int i = 0; i < 25; i++)
        {
            var a = new Audio();
            var r = Radio(a, null, seed: i);
            await r.TriggerDynamicEncounterAsync(new AtsTelemetrySnapshot { SpeedMph = 50 });
            string caller = r.ActivePartner!.Handle;
            r.BeginPushToTalk();
            await r.EndPushToTalkAsync("Yeah I hear you, go ahead");
            Assert.Equal(caller, a.Items[^1].Speaker);
        }
    }

    [Fact]
    public async Task ConversationPrompts_ListEachLineOnce()
    {
        var l = new Llm();
        var r = Radio(new Audio(), l, PersonalityCatalog.CreateDefaultRoster().Take(2).ToList(), new AiSettings { RadioActivity = RadioActivitySetting.VeryBusy });
        await r.TriggerAiToAiBanterAsync(new AtsTelemetrySnapshot());
        Assert.All(l.System.Skip(1), s => Assert.InRange(s.Split("A1 red one").Length - 1, 0, 1));
        Assert.Contains(l.System, s => s.Contains("A1 red one"));
    }

    [Fact]
    public async Task WithoutAGame_TheMechanicIsNotToldThereIsNoWear()
    {
        var l = new Llm();
        await Radio(new Audio(), l).AnswerCallerAsync(new CallerRequest("Bob", "how's the truck", CallerRole.Mechanic, CallerSource.Twitch));
        Assert.DoesNotContain("engine 0%", l.System[0]);
        Assert.Contains("Wear: not known", l.System[0]);
    }

    [Fact]
    public async Task DamageCall_IsSentOnce_EvenWhileTheRadioIsBusySayingIt()
    {
        var sent = new List<string>();
        var now = DateTimeOffset.UtcNow;
        var gate = new TaskCompletionSource();
        var d = new DispatcherService(new AiSettings(), async (f, _, _) => { lock (sent) sent.Add(f); if (f.Contains("new damage")) await gate.Task; return true; }, () => now);
        var t = new DeliveryTripRecord { Destination = "Denver", StartedMidDelivery = true };
        d.OnTripStarted(t);
        t.AddedTruckDamagePercent = 5;
        var s = new AtsTelemetrySnapshot { ConnectionState = ConnectionState.Connected, SpeedMph = 60, JobActive = true, NavigationDistanceRemainingMiles = 200 };
        for (int k = 0; k < 20; k++)
        {
            if (k == 8) gate.SetResult();
            d.Evaluate(s, t);
            await Task.Delay(20);
            now = now.AddSeconds(30);
        }
        Assert.Equal(1, sent.Count(x => x.Contains("new damage")));
    }

    // ---- ElevenLabs ----

    private sealed class Api : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> F = null!;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage q, CancellationToken ct) => F(q, ct);
    }
    private static HttpResponseMessage Json(HttpStatusCode c, string s) => new(c) { Content = new StringContent(s, Encoding.UTF8, "application/json") };
    private static HttpResponseMessage Sound() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[200]) };
    private static AudioItem Line(string who, AudioPriority p = AudioPriority.Normal) => new("Hello there.", p, "cb", true, VoiceId: "onyx", NeuralVoice: "en-US-GuyNeural", Speaker: who);
    private static string Voice(string id, string cat) => $"{{\"voice_id\":\"{id}\",\"name\":\"{id}\",\"category\":\"{cat}\",\"labels\":{{\"gender\":\"male\",\"accent\":\"american\"}}}}";
    private static string Voices(params string[] v) => "{\"voices\":[" + string.Join(",", v) + "]}";

    [Fact]
    public async Task OneVoiceThatDoesNotFit_DoesNotSilenceTheOthers()
    {
        var api = new Api { F = (q, _) => Task.FromResult(
            q.RequestUri!.AbsolutePath.EndsWith("/voices") ? Json(HttpStatusCode.OK, Voices(Voice("pro", "professional"), Voice("good", "professional")))
            : q.RequestUri.AbsolutePath.EndsWith("/pro") ? Json(HttpStatusCode.BadRequest, "{\"detail\":{\"status\":\"voice_not_fine_tuned\",\"message\":\"The voice is not fine-tuned for this model.\"}}")
            : Sound()) };
        string map = Path.GetTempFileName();
        try
        {
            File.WriteAllText(map, "{\"Red\":\"pro\",\"Hank\":\"good\"}");
            var e = new ElevenLabsClient(new AiSettings(), null, () => "k", api, map);
            await e.SynthesizeAsync(Line("Red"), "", default);
            Assert.NotNull(await e.SynthesizeAsync(Line("Hank"), "", default));
        }
        finally { File.Delete(map); }
    }

    [Fact]
    public async Task Truckers_DoNotShareAVoice_WhileThereAreSpareOnes()
    {
        var all = new[] { Voice("prem", "premade") }.Concat(Enumerable.Range(1, 5).Select(i => Voice("mine" + i, "cloned"))).ToArray();
        var api = new Api { F = (q, _) => Task.FromResult(q.RequestUri!.AbsolutePath.EndsWith("/voices") ? Json(HttpStatusCode.OK, Voices(all)) : Sound()) };
        var e = new ElevenLabsClient(new AiSettings(), null, () => "k", api);
        foreach (var w in new[] { "A", "B", "C", "D", "E", "F" }) await e.SynthesizeAsync(Line(w), "", default);
        Assert.Equal(6, e.Assignments.Values.Distinct().Count());
    }

    [Fact]
    public async Task AStalledService_HoldsUpASafetyAlertOnlyBriefly()
    {
        var api = new Api { F = async (q, ct) =>
        {
            if (q.RequestUri!.AbsolutePath.EndsWith("/voices")) return Json(HttpStatusCode.OK, Voices(Voice("p", "premade")));
            await Task.Delay(-1, ct);
            return null!;
        } };
        var e = new ElevenLabsClient(new AiSettings(), null, () => "k", api) { UrgentTimeout = TimeSpan.FromMilliseconds(200) };
        // The service never answers, so only the urgent limit can end this (no tight clock: CI machines get very busy).
        Assert.Null(await e.SynthesizeAsync(Line("Co-driver", AudioPriority.Critical), "", default).WaitAsync(TimeSpan.FromSeconds(60)));
        Assert.Contains("too slow for an urgent call", e.LastError);
        Assert.True(new ElevenLabsClient(new AiSettings(), null, () => "k", api).UrgentTimeout <= TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void DeepSeeksOwnWordingForAMissingModel_IsRecognised() =>
        Assert.True(OpenAiClientService.IsModelProblem(400, "{\"error\":{\"message\":\"Model Not Exist\",\"type\":\"invalid_request_error\"}}"));
}
