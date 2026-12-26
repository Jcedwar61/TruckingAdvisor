using System.Threading.Channels;
using TruckingAdvisor.AI.Convoy;
using TruckingAdvisor.Shared.Diagnostics;
using TruckingAdvisor.Shared.Enums;
using TruckingAdvisor.Shared.Models;

namespace TruckingAdvisor.AI.Streaming;

/// <summary>
/// Runs the streaming features from the settings: Twitch chat -> radio calls, the convoy link, the OBS
/// overlay and the SimHub panel (both served by the same local web server). Call <see cref="ApplyAsync"/> after the settings change; it starts, restarts or stops each part.
/// </summary>
public sealed class StreamHub : IAsyncDisposable
{
    private readonly CBRadioService _radio;
    private readonly AiSettings _settings;
    private readonly VirtualCompanyProfile _company;
    private readonly Func<AtsTelemetrySnapshot> _telemetry;
    private readonly Func<string, TwitchChatClient> _twitchFactory;
    private readonly Func<StreamSettings, string, IConvoyTransport> _transportFactory;
    private readonly ViewerCallGate _gate;
    private readonly Channel<CallerRequest> _calls = Channel.CreateBounded<CallerRequest>(
        new BoundedChannelOptions(3) { FullMode = BoundedChannelFullMode.Wait /* TryWrite says false when full; DropWrite wouldn't */, SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _applyLock = new(1, 1);
    private readonly Queue<string> _announced = new();
    private readonly Task _worker;
    private static readonly HttpClient SharedHttp = new() { Timeout = Timeout.InfiniteTimeSpan };

    private TwitchChatClient? _twitch;
    private string _twitchKey = string.Empty;
    private StreamOverlayServer? _overlay;
    private string _overlayKey = string.Empty;
    private ConvoySync? _convoy;
    private string _convoyKey = string.Empty;
    private bool _wasOnAir;

    public string TwitchStatus { get; private set; } = "Twitch chat is off.";
    public string ConvoyStatus { get; private set; } = "Convoy is off.";
    public string OverlayStatus { get; private set; } = "Overlay is off.";
    public string SimHubStatus { get; private set; } = "The SimHub panel is off.";
    public string? OverlayUrl => _overlay?.Url;
    /// <summary>The SimHub panel's address while it is being served, else null.</summary>
    public string? SimHubPanelUrl => _overlay is { } o && S.SimHubPanelEnabled ? $"http://localhost:{o.Port}/simhub" : null;
    /// <summary>True while the SimHub panel is served (the UI only builds the panel state then).</summary>
    public bool SimHubPanelServing => SimHubPanelUrl is not null;

    /// <summary>
    /// Builds the SimHub panel's data (score, delivery, radio, coaching...). Set by the UI, which owns that state;
    /// it is called on the web server's threads, so it must return a ready-made snapshot.
    /// </summary>
    public Func<object?>? SimHubPanelState { get; set; }
    public ConvoySync? Convoy => _convoy;
    public ViewerCallGate Gate => _gate;
    /// <summary>Raised (on a background thread) when any status text changes.</summary>
    public event Action? StatusChanged;
    /// <summary>Viewer messages that were accepted or ignored, for the settings window's log.</summary>
    public event Action<string>? Activity;

    public StreamHub(CBRadioService radio, AiSettings settings, VirtualCompanyProfile company, Func<AtsTelemetrySnapshot> telemetry,
        Func<string, TwitchChatClient>? twitchFactory = null, Func<StreamSettings, string, IConvoyTransport>? transportFactory = null)
    {
        _radio = radio;
        _settings = settings;
        _company = company;
        _telemetry = telemetry;
        _twitchFactory = twitchFactory ?? (ch => new TwitchChatClient(ch));
        _transportFactory = transportFactory ?? ((s, topic) => new NtfyConvoyTransport(SharedHttp, s.ConvoyServer, topic));
        _gate = new ViewerCallGate(settings.Stream);

        _radio.CallerKeyedUp += OnCallerKeyedUp;
        _radio.CallerAnswered += OnCallerAnswered;
        _radio.TransmissionReceived += OnTransmission;
        _radio.StateChanged += OnRadioState;
        _radio.ChannelChanged += OnChannelChanged;
        _worker = Task.Run(() => WorkerAsync(_cts.Token));
    }

    private StreamSettings S => _settings.Stream;

    /// <summary>Starts, restarts or stops Twitch, the overlay and the convoy to match the settings.</summary>
    public async Task ApplyAsync()
    {
        await _applyLock.WaitAsync();
        try
        {
            await ApplyOverlayAsync();
            await ApplyTwitchAsync();
            await ApplyConvoyAsync();
        }
        finally
        {
            _applyLock.Release();
        }
        PushState();
    }

    private async Task ApplyOverlayAsync()
    {
        // One local web server serves both the overlay and the SimHub panel; it runs while either is on.
        string key = S.OverlayEnabled || S.SimHubPanelEnabled ? $"{S.OverlayPort}|{S.OverlayAllowLan}" : string.Empty;
        if (key != _overlayKey)
        {
            if (_overlay is not null) { await _overlay.DisposeAsync(); _overlay = null; }
            _overlayKey = key;
            if (key.Length > 0)
            {
                try
                {
                    var server = new StreamOverlayServer(S.OverlayPort, BuildOverlayState, S.OverlayAllowLan)
                    {
                        PanelState = PanelState,
                        // Read by TruckingAdvisor's SimHub plugin, which switches SimHub's screens.
                        DecorateCompact = o => { o["autoTriple"] = S.SimHubAutoTriple; o["swapRounds"] = S.SimHubSwapRounds; }
                    };
                    server.Start();
                    _overlay = server;
                }
                catch (Exception ex)
                {
                    _overlayKey = string.Empty;
                    string problem = $"couldn't start on port {S.OverlayPort} ({ex.Message}). Pick another port.";
                    SetOverlayStatus(S.OverlayEnabled ? $"Overlay {problem}" : "Overlay is off.");
                    SetSimHubStatus(S.SimHubPanelEnabled ? $"The SimHub panel {problem}" : "The SimHub panel is off.");
                    return;
                }
            }
        }
        SetOverlayStatus(_overlay is null || !S.OverlayEnabled ? "Overlay is off." : $"Overlay ready: add {_overlay.Url} as a Browser Source in OBS.");
        SetSimHubStatus(SimHubPanelUrl is { } url
            ? $"SimHub panel ready at {url}. Add the dashboard to SimHub below (once), then pick \"TruckingAdvisor\" in SimHub's Dash Studio."
            : "The SimHub panel is off.");
    }

    /// <summary>What /simhub/state.json returns: null while the panel is switched off (the page then says how to turn it on).</summary>
    private object? PanelState()
    {
        if (!S.SimHubPanelEnabled) return null;
        try { return SimHubPanelState?.Invoke(); }
        catch (Exception ex) { AppLog.Error("SimHub panel: building its state failed", ex); return null; }
    }

    private async Task ApplyTwitchAsync()
    {
        string channel = StreamSettings.NormalizeChannel(S.TwitchChannel);
        string key = S.TwitchEnabled && channel.Length > 0 ? channel : string.Empty;
        if (key == _twitchKey) return;
        if (_twitch is not null)
        {
            _twitch.MessageReceived -= OnChatMessage;
            await _twitch.DisposeAsync();
            _twitch = null;
        }
        _twitchKey = key;
        if (key.Length == 0)
        {
            SetTwitchStatus(S.TwitchEnabled ? "Type your Twitch channel name to connect." : "Twitch chat is off.");
            return;
        }
        var client = _twitchFactory(channel);
        client.MessageReceived += OnChatMessage;
        client.StatusChanged += msg => { SetTwitchStatus(msg); PushState(); };
        _twitch = client;
        client.Start();
    }

    private async Task ApplyConvoyAsync()
    {
        string code = ConvoyCrypto.NormalizeCode(S.ConvoyCode);
        string key = S.ConvoyEnabled && code.Length >= ConvoyCrypto.MinCodeLength ? $"{code}|{S.ConvoyServer.Trim()}" : string.Empty;
        if (key.Length == 0)
        {
            // Off, no code yet, or a short code saved by an older version: never join with it.
            SetConvoyStatus(!S.ConvoyEnabled ? "Convoy is off."
                : code.Length == 0 ? "Generate a convoy code (or type the one your convoy uses) - everyone in the convoy uses the same one."
                : ConvoyCrypto.TooShortMessage);
        }
        if (key == _convoyKey) return;
        if (_convoy is not null)
        {
            _radio.Relay = null;
            await _convoy.DisposeAsync();
            _convoy = null;
        }
        _convoyKey = key;
        if (key.Length == 0) return;
        ConvoyCrypto crypto;
        try
        {
            SetConvoyStatus("Preparing the convoy's encryption...");
            crypto = await ConvoyCrypto.CreateAsync(code); // slow on purpose (key stretching): off the UI thread
        }
        catch (Exception ex)
        {
            _convoyKey = string.Empty;
            SetConvoyStatus(ex is ArgumentException ? ConvoyCrypto.TooShortMessage : $"Couldn't set up the convoy: {ex.Message}");
            return;
        }
        var sync = new ConvoySync(_radio, _company, S, _telemetry, _transportFactory(S, crypto.Topic), crypto);
        sync.StatusChanged += msg => SetConvoyStatus(msg, forLog: string.Empty);
        sync.LogLine += line => AppLog.Info($"Stream: convoy: {line}");
        sync.MembersChanged += () =>
        {
            SetConvoyStatus(ConvoySummary(sync), $"In the convoy with {sync.Members.Count} other driver(s).");
            PushState();
        };
        _convoy = sync;
        _radio.Relay = sync;
        sync.Start();
    }

    private static string ConvoySummary(ConvoySync sync)
    {
        var names = sync.Members.Select(m => m.Name).ToList();
        string host = sync.IsEffectiveHost ? "This PC answers for the convoy's AI." : "Another PC answers for the convoy's AI.";
        return names.Count == 0 ? "In the convoy. Waiting for other drivers..." : $"In the convoy with {string.Join(", ", names)}. {host}";
    }

    // ---- Twitch -> radio ----

    /// <summary>
    /// Reports to the Stream window (with names and text) and to app.log (so a test on another PC can be diagnosed later).
    /// The log line never holds viewer names or chat text: only what kind of message it was and how long.
    /// </summary>
    private void Report(string line, string forLog)
    {
        AppLog.Info($"Stream: {forLog}");
        Activity?.Invoke(line);
    }

    /// <summary>The reward id of the last Channel Points redemption seen in chat (the settings window can pick it).</summary>
    public string? LastRewardId { get; private set; }

    private void OnChatMessage(TwitchChatMessage message)
    {
        if (message.CustomRewardId is { Length: > 0 } rewardId)
        {
            string id = new string(rewardId.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').Take(64).ToArray());
            LastRewardId = id;
            Report($"{message.DisplayName} redeemed a Channel Points reward (reward id {id}).",
                $"A Channel Points reward was redeemed (reward id {id}).");
        }
        var call = _gate.TryAccept(message, out string? reason);
        if (call is null)
        {
            if (reason is not "not a command")
                Report($"Ignored {message.DisplayName}: {reason}.", $"Ignored a viewer message ({message.Text.Length} chars): {reason}.");
            return;
        }
        string kind = $"{CommandFor(call.Role)}{(call.FromChannelPoints ? ", channel points" : "")}, {call.Text.Length} chars";
        if (!Enqueue(call)) Report($"Ignored {message.DisplayName}: too many calls waiting.", $"Ignored a viewer call ({kind}): too many calls waiting.");
        else Report($"{message.DisplayName} is on the air: \"{call.Text}\"", $"A viewer call is on the air ({kind}).");
        PushState();
    }

    /// <summary>Queues a viewer call (max 3 waiting). False when the queue is full.</summary>
    public bool Enqueue(ViewerCall call) => _calls.Writer.TryWrite(new CallerRequest(call.DisplayName, call.Text, call.Role, CallerSource.Twitch)
    {
        SpokenName = ViewerCallGate.SpeakableName(call.DisplayName),
        SpeakCallerLine = S.ReadViewerMessageAloud
    });

    /// <summary>Plays a pretend viewer call (Settings > Test), skipping cooldowns, to check audio and the overlay.</summary>
    public bool SimulateViewer(string displayName, string text)
    {
        var parsed = ViewerCallGate.ParseCommand(text);
        var role = parsed?.Role ?? CallerRole.Trucker;
        string body = ViewerCallGate.Clean(parsed?.Body ?? text);
        if (body.Length == 0) body = "Radio check, how's it looking out there?";
        return Enqueue(new ViewerCall(displayName.ToLowerInvariant(), displayName, body, role, false));
    }

    /// <summary>Longest one call may take (wait + reply + speech) before the next one gets its turn.</summary>
    public TimeSpan CallTimeout { get; set; } = TimeSpan.FromMinutes(3);

    private async Task WorkerAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var request in _calls.Reader.ReadAllAsync(ct))
            {
                // One stuck call (a voice that never finishes playing, a hung request) must not block every later one.
                using var perCall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                perCall.CancelAfter(CallTimeout);
                bool ok;
                try { ok = await _radio.AnswerCallerAsync(request, perCall.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { ok = false; }
                catch (Exception ex) { AppLog.Error("Stream: answering a caller failed", ex); ok = false; }
                string problem = _radio.LastCallerProblem ?? "the radio was busy or off";
                if (!ok)
                    Report($"Couldn't put {request.CallerName} on the air: {problem}.", $"Couldn't put a viewer call on the air: {problem}.");
                else
                    Report($"{request.CallerName} was answered on the radio.", "A viewer call was answered on the radio.");
                PushState();
            }
        }
        catch (OperationCanceledException) { }
    }

    // ---- Radio -> overlay ----

    private static string CommandFor(CallerRole role) => ViewerCallGate.AllCommands.First(c => c.Role == role).Command;

    private void Remember(string text)
    {
        lock (_announced)
        {
            _announced.Enqueue(text);
            while (_announced.Count > 10) _announced.Dequeue();
        }
    }

    private void OnCallerKeyedUp(object? sender, (CallerRequest Request, int Channel) e)
    {
        Remember(e.Request.Text);
        _overlay?.PushLine(new
        {
            kind = "caller",
            source = e.Request.Source == CallerSource.Twitch ? "twitch" : "convoy",
            command = e.Request.Source == CallerSource.Twitch ? CommandFor(e.Request.Role) : null,
            handle = e.Request.CallerName,
            text = e.Request.Text,
            channel = e.Channel
        });
    }

    private void OnCallerAnswered(object? sender, (CallerRequest Request, string Responder, string Reply, int Channel) e)
    {
        Remember(e.Reply);
        _overlay?.PushLine(new { kind = "reply", handle = e.Responder, text = e.Reply, channel = e.Channel });
    }

    private void OnTransmission(object? sender, (string Speaker, string Handle, string Transcript, int Channel) e)
    {
        lock (_announced) if (_announced.Contains(e.Transcript)) return; // already shown as a caller or reply
        _overlay?.PushLine(new { kind = "line", handle = e.Handle, text = e.Transcript, channel = e.Channel });
    }

    private void OnChannelChanged(object? sender, int channel) => PushState();

    private void OnRadioState(object? sender, CBRadioState state)
    {
        bool onAir = state is CBRadioState.PlayingAiResponse or CBRadioState.PlayingTransmission or CBRadioState.IncomingTransmission;
        if (onAir == _wasOnAir) return;
        _wasOnAir = onAir;
        PushState();
    }

    /// <summary>Everything the overlay shows. Never includes the convoy code (it would let stream viewers join).</summary>
    public object BuildOverlayState() => new
    {
        streamer = _company.DisplayHandle,
        channel = _radio.ActiveChannel is CBRadioService.DispatchChannel or CBRadioService.EmergencyChannel ? 19 : _radio.ActiveChannel,
        radio = _wasOnAir ? "rx" : "idle",
        ai = _radio.AiAvailable,
        twitch = new
        {
            enabled = S.TwitchEnabled,
            connected = _twitch?.IsConnected == true,
            channel = _twitchKey,
            cooldownRemaining = _gate.SecondsUntilOpen(),
            globalCooldown = Math.Max(0, S.GlobalCooldownSeconds),
            userCooldown = Math.Max(0, S.UserCooldownSeconds),
            subsOnly = S.SubscribersOnly
        },
        commands = _gate.EnabledCommands().Select(c => new { command = c.Command, aliases = c.Aliases, description = c.Description, example = c.Example }),
        // Only advertised once a reward is chosen: until then redemptions are ordinary chat.
        channelPoints = new { enabled = S.ChannelPointsEnabled && (S.ChannelPointsRewardId ?? "").Trim().Length > 0, reward = S.ChannelPointsRewardName },
        convoy = new { active = _convoy is not null, members = _convoy?.Members.Select(m => m.Name).ToArray() ?? Array.Empty<string>() }
    };

    /// <summary>Re-sends the overlay state (e.g. after the CB channel changed).</summary>
    public void PushState() => _overlay?.PushState();

    private void SetTwitchStatus(string s) { if (s != TwitchStatus) AppLog.Info($"Stream: {s}"); TwitchStatus = s; StatusChanged?.Invoke(); }
    /// <param name="forLog">What app.log gets instead (no driver names); empty: the caller logs it itself.</param>
    private void SetConvoyStatus(string s, string? forLog = null)
    {
        if (s != ConvoyStatus && forLog is not { Length: 0 }) AppLog.Info($"Stream: {forLog ?? s}");
        ConvoyStatus = s;
        StatusChanged?.Invoke();
    }
    private void SetOverlayStatus(string s) { if (s != OverlayStatus) AppLog.Info($"Stream: {s}"); OverlayStatus = s; StatusChanged?.Invoke(); }
    private void SetSimHubStatus(string s) { if (s != SimHubStatus) AppLog.Info($"SimHub: {s}"); SimHubStatus = s; StatusChanged?.Invoke(); }

    public async ValueTask DisposeAsync()
    {
        _radio.CallerKeyedUp -= OnCallerKeyedUp;
        _radio.CallerAnswered -= OnCallerAnswered;
        _radio.TransmissionReceived -= OnTransmission;
        _radio.StateChanged -= OnRadioState;
        _radio.ChannelChanged -= OnChannelChanged;
        _cts.Cancel();
        _calls.Writer.TryComplete();
        if (_twitch is not null) await _twitch.DisposeAsync();
        if (_convoy is not null) { _radio.Relay = null; await _convoy.DisposeAsync(); }
        if (_overlay is not null) await _overlay.DisposeAsync();
        try { await _worker.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
    }
}
