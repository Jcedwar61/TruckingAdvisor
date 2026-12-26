using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TruckingAdvisor.AI;
using TruckingAdvisor.Audio;
using TruckingAdvisor.Shared.Enums;
using TruckingAdvisor.Shared.Interfaces;
using TruckingAdvisor.Shared.Models;

namespace TruckingAdvisor.UI;

/// <summary>
/// AI &amp; radio settings. The API key goes straight to DPAPI storage and is never shown again.
/// </summary>
public sealed class AiSettingsWindow : Window
{
    private readonly AiSettings _s;
    private readonly OpenAiClientService _client;
    private readonly LlmRouter? _router;
    private readonly ElevenLabsClient? _eleven;
    private readonly PasswordBox _elKey = new();
    private readonly TextBlock _elStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _rating = new(), _writer = new();
    private readonly PasswordBox _dsKey = new();
    private readonly TextBlock _dsKeyStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _writerInUse = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly TextBox _dsPriceIn = new(), _dsPriceOut = new();
    private readonly VirtualCompanyProfile _company;
    private readonly ComboBox _free = new();
    private readonly TextBlock _freeAbout = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, FontSize = 11 };
    private readonly PasswordBox _freeKey = new();
    private readonly TextBox _cloudflareId = new();
    private readonly TextBlock _freeStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _freeInUse = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly CheckBox _freeFirst = new() { Content = "Use free AI first, paid AI only as backup" };
    private readonly CheckBox _freeLocal = new() { Content = "Use it (it must be running on this PC)" };
    private FrameworkElement _freeKeyRow = null!, _cloudflareRow = null!;

    private readonly CheckBox _enabled = new() { Content = "Enable AI (CB truckers, dispatcher, voice)" };
    private readonly PasswordBox _key = new();
    private readonly TextBlock _keyStatus = new();
    private readonly TextBox _maxTokens = new(), _requestLimit = new(), _spendLimit = new();
    private readonly ComboBox _quality = new(), _voiceEngine = new();
    private readonly TextBlock _modelsInUse = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly TextBlock _voiceTestResult = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Func<VoiceEngine, Task<string>>? _testVoices;
    private readonly Func<int, Task<string>>? _testMic;
    private readonly ComboBox _speechMode = new(), _whisperModel = new();
    private readonly CheckBox _keepMicReady = new() { Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Keep the microphone ready so your first word isn't cut off (only the last half second is held in memory; nothing is saved or sent until you press push-to-talk)" } };
    private readonly TextBlock _micTestResult = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBox _priceIn = new(), _priceOut = new(), _priceStt = new(), _priceTts = new();
    private readonly TextBox _handle = new(), _companyName = new();
    private readonly CheckBox _mic = new() { Content = "Use my microphone for push-to-talk (recorded only while the PTT key is held)" };
    private readonly ComboBox _activity = new();
    private readonly TextBlock _usage = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _dispatcherName = new(), _hq = new(), _maxUnsolicited = new();
    private readonly ComboBox _mode = new(), _coDriver = new(), _dispatch = new();
    private readonly CheckBox _remember = new() { Content = "Truckers remember our conversations (stored only on this PC)" };
    private readonly CheckBox _clean = new() { Content = "Clean audio (no radio static or filter)" };
    private readonly ComboBox _micDevice = new(), _radioOut = new(), _advisorOut = new(), _dispatchOut = new();
    private readonly Slider _radioVol = Vol(), _dispatchVol = Vol(), _advisorVol = Vol();
    private readonly ComboBox _pipeline = new();
    private readonly ComboBox _units = new();
    private readonly CheckBox _announceFines = new() { Content = "Co-driver says fines out loud (tolls and fares are only listed, never spoken)" };
    private readonly CheckBox _autoUpdate = new() { Content = "Check for updates automatically and download them in the background" };
    private readonly CheckBox _updateOnExit = new() { Content = "Install a downloaded update when I close the app" };

    public AiSettingsWindow(AiSettings settings, OpenAiClientService client, LlmRouter? router, VirtualCompanyProfile company,
        Func<VoiceEngine, Task<string>>? testVoices = null, Func<int, Task<string>>? testMic = null, ElevenLabsClient? elevenLabs = null)
    {
        _eleven = elevenLabs;
        _testVoices = testVoices;
        _testMic = testMic;
        _s = settings;
        _client = client;
        _router = router;
        _company = company;
        Title = "AI & Radio Settings";
        Width = 620;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "CardBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");

        var form = new StackPanel { Margin = new Thickness(16) };
        form.Children.Add(Header("Driver"));
        form.Children.Add(Row("Your CB handle", _handle));
        form.Children.Add(Row("Company name", _companyName));
        form.Children.Add(Row("Headquarters", _hq));
        form.Children.Add(Row("Dispatcher's name", _dispatcherName));

        form.Children.Add(Header("Radio, dispatch & co-driver"));
        EnumPicker.Fill<ConversationTimingMode>(_mode);
        EnumPicker.Fill<CoDriverPersonality>(_coDriver);
        EnumPicker.Fill<DispatchContactLevel>(_dispatch);
        form.Children.Add(Row("Conversation mode", _mode));
        form.Children.Add(Indent(new TextBlock { Text = "Brief / Natural / Chatty set reply length. Quiet: truckers only answer when called. Immersive: occasional unsolicited chatter.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, FontSize = 11 }));
        form.Children.Add(Row("Co-driver personality", _coDriver));
        form.Children.Add(Row("Dispatch contact", _dispatch));
        form.Children.Add(Row("Max unprompted calls / hour", _maxUnsolicited));
        _rating.ItemsSource = new[] { "TV-friendly (clean, no swearing)", "R-rated (uncensored: swearing, raunchy and dark humour)" };
        form.Children.Add(Row("Radio language", _rating));
        form.Children.Add(Indent(new TextBlock
        {
            Text = "Applies to every AI voice: truckers, their conversations with each other, and dispatch. R-rated is uncensored adult talk; the only lines are slurs/hate and anything involving minors. Bindable in More > Controls.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, FontSize = 11
        }));
        form.Children.Add(_remember);
        form.Children.Add(_announceFines);
        _units.ItemsSource = new[] { "Auto (ATS miles, ETS2 kilometres)", "Imperial (mi, MPH, gal, lbs, °F)", "Metric (km, km/h, L, kg, °C)" };
        form.Children.Add(Row("Units", _units));

        form.Children.Add(Header("Voices"));
        // Order must match the VoiceEngine enum values.
        _voiceEngine.ItemsSource = new[]
        {
            "Free neural voices (Microsoft, natural; needs internet) - recommended",
            "Windows voices (offline, more robotic)",
            "OpenAI voices (uses your API key; costs money; OpenAI ends them on 6 January 2027)",
            "On-device voice (natural, offline, one-time ~145 MB download)",
            "On-device voice, best quality (offline, ~150 MB download; slower to start speaking)",
            "ElevenLabs voices (the most lifelike; uses your ElevenLabs key and credits)"
        };
        form.Children.Add(Row("Truckers & co-driver speak with", _voiceEngine));
        var testRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(150, 4, 0, 0) };
        var testButton = Button("Test voices", async (_, _) =>
        {
            if (_testVoices is null) return;
            _voiceTestResult.Text = "Playing a test line from a trucker, dispatch and your co-driver...";
            try { _voiceTestResult.Text = await _testVoices((VoiceEngine)Math.Max(0, _voiceEngine.SelectedIndex)); }
            catch (Exception ex) { _voiceTestResult.Text = $"Voice test failed: {ex.Message}"; }
        });
        testRow.Children.Add(testButton);
        form.Children.Add(testRow);
        form.Children.Add(Indent(_voiceTestResult));
        form.Children.Add(Indent(new TextBlock
        {
            Text = "Each trucker, your dispatcher and your co-driver have their own voice. If the free neural voices can't be reached (no internet), a Windows voice speaks instead, so nobody goes silent. The on-device voice needs no internet and costs nothing; it downloads once and then stays on this PC.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, FontSize = 11
        }));

        form.Children.Add(Header("ElevenLabs (optional)"));
        form.Children.Add(Indent(new TextBlock
        {
            Text = "Add your ElevenLabs key and pick \"ElevenLabs voices\" above. Every trucker, your dispatcher and your co-driver are matched to " +
                   "their own voice from your ElevenLabs account (right gender and accent; voices you add on elevenlabs.io are used too) and keep it. " +
                   "Lines use your ElevenLabs credits, so the free voices take over when credits run out or ElevenLabs can't be reached. Get a key at elevenlabs.io.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, FontSize = 11
        }));
        form.Children.Add(Row("ElevenLabs API key", _elKey));
        var elButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(150, 4, 0, 0) };
        elButtons.Children.Add(Button("Save key (encrypted)", async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_elKey.Password)) { _elStatus.Text = "Paste a key first."; return; }
            ApiKeyStore.Save(_elKey.Password, AiLlmProvider.ElevenLabs);
            _elKey.Clear();
            _elStatus.Text = "Key saved (encrypted for your Windows account). Checking it...";
            await CheckElevenLabsAsync();
        }));
        elButtons.Children.Add(Button("Check key", async (_, _) => await CheckElevenLabsAsync()));
        elButtons.Children.Add(Button("Reassign voices", (_, _) =>
        {
            _eleven?.ResetAssignments();
            _elStatus.Text = "Everyone will be matched to a voice again on their next line.";
        }));
        elButtons.Children.Add(Button("Delete saved key", (_, _) =>
        {
            ApiKeyStore.Delete(AiLlmProvider.ElevenLabs);
            _elStatus.Text = "Saved key deleted. The free voices will speak.";
        }));
        form.Children.Add(elButtons);
        form.Children.Add(Indent(_elStatus));

        form.Children.Add(Header("Speech recognition (push-to-talk)"));
        form.Children.Add(_mic);
        _speechMode.ItemsSource = new[]
        {
            "Automatic: OpenAI with a key, else Whisper (recommended)",
            "Whisper on this PC only (free, private, offline)",
            "OpenAI first (needs AI on), Whisper on this PC as backup",
            "Windows basic recognition (least accurate)"
        };
        form.Children.Add(Row("Recognize speech with", _speechMode));
        _whisperModel.ItemsSource = new[] { "Accurate (~180 MB; several seconds per message, for very fast PCs)", "Fast (~60 MB, quick replies; recommended)" };
        form.Children.Add(Row("Offline model", _whisperModel));
        form.Children.Add(_keepMicReady);
        var micRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(150, 4, 0, 0) };
        micRow.Children.Add(Button("Test microphone (4 s)", async (_, _) =>
        {
            if (_testMic is null) return;
            _micTestResult.Text = "Speak now: \"Breaker one-nine, Big Red, you got a copy?\"";
            try { _micTestResult.Text = await _testMic(4); }
            catch (Exception ex) { _micTestResult.Text = $"Microphone test failed: {ex.Message}"; }
        }));
        form.Children.Add(micRow);
        form.Children.Add(Indent(_micTestResult));
        form.Children.Add(Indent(new TextBlock
        {
            Text = "Whisper is the same offline recognizer SimCoach uses; the model downloads once. Every recognizer is told your handle, the truckers' handles, your dispatcher, your cities and CB slang, and silent clips are never sent.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, FontSize = 11
        }));

        form.Children.Add(Header("Audio devices & volume"));
        var outputs = new[] { "Windows default" }.Concat(WindowsAudioSink.ListOutputDevices()).ToList();
        foreach (var c in new[] { _radioOut, _advisorOut, _dispatchOut }) c.ItemsSource = outputs;
        _micDevice.ItemsSource = MicrophoneRecorder.ListDevices();
        form.Children.Add(Row("Microphone", _micDevice));
        form.Children.Add(Row("CB radio output", _radioOut));
        form.Children.Add(Row("Dispatcher output", _dispatchOut));
        form.Children.Add(Row("Co-driver output", _advisorOut));
        form.Children.Add(Row("CB radio volume", _radioVol));
        form.Children.Add(Row("Dispatcher volume", _dispatchVol));
        form.Children.Add(Row("Co-driver volume", _advisorVol));
        form.Children.Add(_clean);

        form.Children.Add(Header("AI"));
        form.Children.Add(_enabled);
        AddFreeAi(form);

        form.Children.Add(Header("OpenAI (paid)"));
        form.Children.Add(Row("API key", _key));
        var keyButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(150, 4, 0, 0) };
        keyButtons.Children.Add(Button("Save key (encrypted)", SaveKey));
        keyButtons.Children.Add(Button("Delete saved key", DeleteKey));
        form.Children.Add(keyButtons);
        form.Children.Add(Indent(_keyStatus));
        _quality.ItemsSource = Enum.GetValues<AiQuality>().Select(AiModelCatalog.Describe).ToList();
        form.Children.Add(Row("AI quality", _quality));
        form.Children.Add(Indent(new TextBlock
        {
            Text = "No model names to pick: TruckingAdvisor has built-in lists of OpenAI models for each quality level, uses the best one your key can use, and switches automatically if OpenAI retires one.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, FontSize = 11
        }));
        _modelsInUse.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        form.Children.Add(Indent(_modelsInUse));
        _pipeline.ItemsSource = new[] { "Standard (cheapest)", "Realtime voice (faster, more natural replies; costs more)" };
        form.Children.Add(Row("Voice conversation mode", _pipeline));
        form.Children.Add(Row("Longest reply (tokens)", _maxTokens));
        form.Children.Add(Indent(new TextBlock
        {
            Text = "When AI is on, OpenAI (only with an OpenAI key) receives: your push-to-talk recording (for transcription), what was said on the radio, and a short summary of game data (speed, fuel, load, destination). Nothing is sent while you aren't talking or chatter is off.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, FontSize = 11
        }));
        EnumPicker.Fill<RadioActivitySetting>(_activity);
        form.Children.Add(Row("Background radio activity", _activity));
        form.Children.Add(Indent(new TextBlock
        {
            Text = "Busier radio: the truckers talk to each other more often and for longer, and sometimes chime in after one of them answers you.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, FontSize = 11
        }));

        form.Children.Add(Header("DeepSeek (paid, optional second AI)"));
        form.Children.Add(Indent(new TextBlock
        {
            Text = "Used when free AI isn't set up or has run out. Add a DeepSeek key and the truckers' conversations with each other are written by DeepSeek (lively and inexpensive) while OpenAI keeps the quick replies to you. Either AI works alone too, and each covers for the other if it fails. Get a key at platform.deepseek.com.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, FontSize = 11
        }));
        form.Children.Add(Row("DeepSeek API key", _dsKey));
        var dsButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(150, 4, 0, 0) };
        dsButtons.Children.Add(Button("Save key (encrypted)", (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_dsKey.Password)) { _dsKeyStatus.Text = "Paste a key first."; return; }
            ApiKeyStore.Save(_dsKey.Password, AiLlmProvider.DeepSeek);
            _dsKey.Clear();
            _dsKeyStatus.Text = "Key saved (encrypted for your Windows account).";
            ShowWriter();
        }));
        dsButtons.Children.Add(Button("Delete saved key", (_, _) =>
        {
            ApiKeyStore.Delete(AiLlmProvider.DeepSeek);
            _dsKeyStatus.Text = "Saved key deleted.";
            ShowWriter();
        }));
        form.Children.Add(dsButtons);
        form.Children.Add(Indent(_dsKeyStatus));
        _writer.ItemsSource = new[] { "Automatic (free AI if set up, then DeepSeek, then OpenAI)", "OpenAI", "DeepSeek" };
        form.Children.Add(Row("Conversations written by", _writer));
        _writerInUse.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        form.Children.Add(Indent(_writerInUse));
        _writer.SelectionChanged += (_, _) => ShowWriter();

        form.Children.Add(Header("Spending (estimates; your OpenAI dashboard is the source of truth)"));
        form.Children.Add(Row("Daily request limit", _requestLimit));
        form.Children.Add(Row("Daily spend limit (USD)", _spendLimit));
        form.Children.Add(Indent(new TextBlock
        {
            Text = "Free AI counts towards the request limit but never towards the spend limit. The spend limit uses built-in cost estimates for each model actually used (set on the high side, so it stops a little early), " +
                   "unless you enter prices below. Leave a price at 0 to use the built-in estimate; prices you enter (from openai.com/api/pricing) " +
                   "replace it, and the chat prices then apply to every OpenAI chat model the app falls back to.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, FontSize = 11
        }));
        form.Children.Add(Row("Chat input $ / 1M tokens", _priceIn));
        form.Children.Add(Row("Chat output $ / 1M tokens", _priceOut));
        form.Children.Add(Row("Transcription $ / minute", _priceStt));
        form.Children.Add(Row("Voice $ / 1M characters", _priceTts));
        form.Children.Add(Row("DeepSeek input $ / 1M", _dsPriceIn));
        form.Children.Add(Row("DeepSeek output $ / 1M", _dsPriceOut));
        form.Children.Add(Indent(_usage));

        form.Children.Add(Header("Updates"));
        form.Children.Add(_autoUpdate);
        form.Children.Add(_updateOnExit);
        form.Children.Add(Indent(new TextBlock
        {
            Text = "Updates come from the project's GitHub releases and are checked against their published SHA-256 checksum before installing. Your trips, truckers and settings are kept.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, FontSize = 11
        }));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(Button("Save", (_, _) => SaveAndClose()));
        buttons.Children.Add(Button("Cancel", (_, _) => { DialogResult = false; }));
        form.Children.Add(buttons);

        Content = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Min(820, SystemParameters.WorkArea.Height - 60) };
        LoadValues();
    }

    private FreeAiClient? SelectedFree => _router is { } r && _free.SelectedIndex >= 0 && _free.SelectedIndex < r.Free.Count ? r.Free[_free.SelectedIndex] : null;

    private void AddFreeAi(StackPanel form)
    {
        if (_router is null) return;
        form.Children.Add(Header("Free AI (no cost)"));
        form.Children.Add(Indent(new TextBlock
        {
            Text = "Pick a service, get a free key on its website, save it here and tick Enable AI. Set up more than one and they cover for each other when one's free allowance runs out. " +
                   "They receive what's said on the radio and a short summary of game data (speed, fuel, load, destination), never your voice recordings.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, FontSize = 11
        }));
        form.Children.Add(Row("Service", _free));
        form.Children.Add(Indent(_freeAbout));
        form.Children.Add(_freeKeyRow = Row("Free key", _freeKey));
        form.Children.Add(_cloudflareRow = Row("Account ID", _cloudflareId));
        form.Children.Add(Indent(_freeLocal));
        var save = Button("Save key (encrypted)", async (_, _) =>
        {
            if (SelectedFree is not { } f) return;
            if (!string.IsNullOrWhiteSpace(_freeKey.Password)) ApiKeyStore.Save(_freeKey.Password.Trim(), f.Provider.Id);
            else if (!ApiKeyStore.Exists(f.Provider.Id)) { _freeStatus.Text = "Paste a key first."; return; }
            _freeKey.Clear();
            await CheckFreeAsync(f);
        });
        var delete = Button("Delete saved key", (_, _) =>
        {
            if (SelectedFree is not { } f) return;
            ApiKeyStore.Delete(f.Provider.Id);
            f.Reset();
            ShowFree();
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(150, 4, 0, 0) };
        buttons.Children.Add(save);
        buttons.Children.Add(Button("Check", async (_, _) => { if (SelectedFree is { } f) await CheckFreeAsync(f); }));
        buttons.Children.Add(delete);
        form.Children.Add(buttons);
        form.Children.Add(Indent(_freeStatus));
        form.Children.Add(Indent(_freeFirst));
        _freeInUse.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        form.Children.Add(Indent(_freeInUse));

        _freeLocal.Click += (_, _) =>
        {
            bool on = _freeLocal.IsChecked == true;
            if (SelectedFree?.Provider.Id == AiLlmProvider.Ollama) _s.OllamaEnabled = on;
            else if (SelectedFree?.Provider.Id == AiLlmProvider.LmStudio) _s.LmStudioEnabled = on;
            _s.Save();
            ShowFree();
        };
        _free.ItemsSource = _router.Free.Select(f => f.Provider.Name).ToList();
        _free.SelectionChanged += (_, _) =>
        {
            _freeKey.Clear();
            bool key = SelectedFree?.Provider.NeedsKey == true;
            _freeKeyRow.Visibility = save.Visibility = delete.Visibility = key ? Visibility.Visible : Visibility.Collapsed;
            _freeLocal.Visibility = key ? Visibility.Collapsed : Visibility.Visible;
            _cloudflareRow.Visibility = SelectedFree?.Provider.Id == AiLlmProvider.Cloudflare ? Visibility.Visible : Visibility.Collapsed;
            ShowFree();
        };
        _cloudflareId.Text = _s.CloudflareAccountId;
        _freeFirst.IsChecked = _s.FreeAiFirst;
        // Open on one that is already set up, else on the first (the best to start with).
        _free.SelectedIndex = Math.Max(0, _router.Free.ToList().FindIndex(f => f.IsSetUp));
    }

    private void ShowFree()
    {
        if (SelectedFree is not { } f || _router is null) return;
        _freeAbout.Text = f.Provider.About + (f.Provider.NeedsKey ? $" Get a key at {f.Provider.KeyPage}." : "");
        _freeLocal.IsChecked = f.IsSetUp;
        if (!f.IsSetUp && f.Provider.NeedsKey && ApiKeyStore.Exists(f.Provider.Id))
            _freeStatus.Text = f.Provider.Id == AiLlmProvider.Cloudflare
                ? "A key is saved, but Cloudflare also needs your account ID (32 letters and digits)."
                : "The saved key can't be read (it was saved by another Windows user). Paste it again.";
        else _freeStatus.Text = (f.IsSetUp ? f.Provider.NeedsKey ? "A key is saved (encrypted for your Windows account)." : "Switched on." : f.Provider.NeedsKey ? "No key saved." : "Switched off.")
            + (f.IsSetUp && f.LastError is { } err ? $" Last problem: {err}" : "");
        var ready = _router.Free.Where(x => x.IsSetUp).Select(x => x.Provider.Name).ToList();
        _freeInUse.Text = ready.Count == 0 ? "No free AI is set up yet." : "Set up: " + string.Join(", ", ready) + ".";
        ShowWriter();
    }

    private async Task CheckFreeAsync(FreeAiClient f)
    {
        if (f.Provider.Id == AiLlmProvider.Cloudflare && _s.CloudflareAccountId != _cloudflareId.Text.Trim())
        {
            _s.CloudflareAccountId = _cloudflareId.Text.Trim();
            _s.Save();
        }
        _freeStatus.Text = $"Checking {f.Provider.Name}...";
        string result;
        try { result = await f.CheckAsync(); }
        catch (Exception ex) { result = $"Check failed: {ex.Message}"; }
        ShowFree();
        if (ReferenceEquals(f, SelectedFree)) _freeStatus.Text = result;
    }

    private void LoadValues()
    {
        var inv = CultureInfo.InvariantCulture;
        _handle.Text = _company.PlayerHandle;
        _companyName.Text = _company.CompanyName;
        _enabled.IsChecked = _s.GlobalAiEnabled;
        _quality.SelectedIndex = (int)_s.Quality;
        _speechMode.SelectedIndex = Math.Clamp(_s.SpeechRecognitionMode, 0, 3);
        _whisperModel.SelectedIndex = _s.WhisperAccurate ? 0 : 1;
        _keepMicReady.IsChecked = _s.KeepMicReady;
        _voiceEngine.SelectedIndex = (int)_s.VoiceEngine;
        _modelsInUse.Text = $"In use now: {_s.ChatModel} (chat), {_s.SpeechToTextModel} (listening), {_s.RealtimeModel} (realtime).";
        _maxTokens.Text = _s.MaxResponseTokens.ToString(inv);
        _mic.IsChecked = _s.MicrophoneEnabled;
        EnumPicker.Select(_activity, _s.RadioActivity);
        _requestLimit.Text = _s.DailyRequestLimit.ToString(inv);
        _spendLimit.Text = _s.DailySpendLimitUsd.ToString(inv);
        _priceIn.Text = _s.ChatInputPricePerMillionTokens.ToString(inv);
        _priceOut.Text = _s.ChatOutputPricePerMillionTokens.ToString(inv);
        _priceStt.Text = _s.SpeechToTextPricePerMinute.ToString(inv);
        _priceTts.Text = _s.TextToSpeechPricePerMillionChars.ToString(inv);
        _pipeline.SelectedIndex = _s.VoicePipeline == VoicePipeline.Realtime ? 1 : 0;
        _autoUpdate.IsChecked = _s.AutoUpdate;
        _units.SelectedIndex = (int)_s.Units;
        _announceFines.IsChecked = _s.AnnounceFines;
        _updateOnExit.IsChecked = _s.InstallUpdatesOnExit;
        _hq.Text = _company.Headquarters;
        _dispatcherName.Text = _company.DispatcherName;
        EnumPicker.Select(_mode, _s.ConversationMode);
        EnumPicker.Select(_coDriver, _s.CoDriver);
        EnumPicker.Select(_dispatch, _s.DispatchContact);
        _maxUnsolicited.Text = _s.MaxUnsolicitedPerHour.ToString(inv);
        _remember.IsChecked = _s.RememberConversations;
        _clean.IsChecked = _s.CleanAudio;
        _radioOut.SelectedIndex = _s.RadioOutputDevice + 1;
        _dispatchOut.SelectedIndex = _s.DispatcherOutputDevice + 1;
        _advisorOut.SelectedIndex = _s.AdvisorOutputDevice + 1;
        _micDevice.SelectedIndex = Math.Max(0, _s.MicrophoneDevice);
        _radioVol.Value = _s.RadioVolume;
        _dispatchVol.Value = _s.DispatcherVolume;
        _advisorVol.Value = _s.AdvisorVolume;
        _elStatus.Text = ApiKeyStore.Exists(AiLlmProvider.ElevenLabs)
            ? "A key is saved (encrypted for your Windows account)." + (_eleven?.LastError is { } elErr ? $" Last problem: {elErr}" : "")
            : "No key saved (optional).";
        _rating.SelectedIndex = (int)_s.Rating;
        _writer.SelectedIndex = (int)_s.ConversationWriter;
        _dsKeyStatus.Text = ApiKeyStore.Exists(AiLlmProvider.DeepSeek) ? "A key is saved (encrypted for your Windows account)." : "No key saved (optional).";
        _dsPriceIn.Text = _s.DeepSeekInputPricePerMillionTokens.ToString(inv);
        _dsPriceOut.Text = _s.DeepSeekOutputPricePerMillionTokens.ToString(inv);
        ShowWriter();
        _keyStatus.Text = ApiKeyStore.Exists(_s.Provider) ? "A key is saved (encrypted for your Windows account)." : "No key saved.";
        var u = _client.Usage.Data;
        _usage.Text = $"Today: {u.Today.Requests} requests, {u.Today.InputTokens + u.Today.OutputTokens:N0} tokens, ~${u.Today.EstimatedCostUsd:F4}\n" +
                      $"All time: {u.Lifetime.Requests} requests, {u.Lifetime.InputTokens + u.Lifetime.OutputTokens:N0} tokens, ~${u.Lifetime.EstimatedCostUsd:F4}" +
                      (_client.LastError is { } err ? $"\nLast error: {err}" : string.Empty) +
                      (_router?.DeepSeek.LastError is { } dsErr ? $"\nLast DeepSeek error: {dsErr}" : string.Empty) +
                      (u.Today.ElevenLabsCharacters > 0 || u.Lifetime.ElevenLabsCharacters > 0
                          ? $"\nElevenLabs: {u.Today.ElevenLabsCharacters:N0} characters today, {u.Lifetime.ElevenLabsCharacters:N0} all time (paid from your ElevenLabs credits)"
                          : string.Empty);
    }

    private async Task CheckElevenLabsAsync()
    {
        if (_eleven is null) return;
        _elStatus.Text = "Checking with ElevenLabs...";
        try { _elStatus.Text = (await _eleven.CheckAsync()).Message; }
        catch (Exception ex) { _elStatus.Text = $"Check failed: {ex.Message}"; }
    }

    /// <summary>Shows which AI and model writes the truckers' conversations, so it's never a mystery.</summary>
    private void ShowWriter()
    {
        if (_router is null) { _writerInUse.Text = ""; return; }
        var saved = _s.ConversationWriter;
        _s.ConversationWriter = (ConversationWriter)Math.Max(0, _writer.SelectedIndex);   // preview the choice
        string planned = _router.PlannedConversationWriter();
        _s.ConversationWriter = saved;
        string last = _router.LastUsed(LlmJob.Conversation);
        if (string.IsNullOrEmpty(last)) last = _s.ConversationModel;
        _writerInUse.Text = planned == "offline lines"
            ? "No AI is ready, so the truckers use built-in offline lines."
            : $"Conversations are written by {planned}" + (string.IsNullOrEmpty(last) ? ", using its best writing model." : $". Last used: {last}.");
    }

    private void SaveKey(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_key.Password)) { _keyStatus.Text = "Paste a key first."; return; }
        ApiKeyStore.Save(_key.Password, _s.Provider);
        _key.Clear();
        _keyStatus.Text = "Key saved (encrypted for your Windows account).";
    }

    private void DeleteKey(object sender, RoutedEventArgs e)
    {
        ApiKeyStore.Delete(_s.Provider);
        _keyStatus.Text = "Saved key deleted.";
    }

    private void SaveAndClose()
    {
        var inv = CultureInfo.InvariantCulture;
        _company.PlayerHandle = _handle.Text.Trim();
        if (!string.IsNullOrWhiteSpace(_companyName.Text)) _company.CompanyName = _companyName.Text.Trim();
        _s.VoicePipeline = _pipeline.SelectedIndex == 1 ? VoicePipeline.Realtime : VoicePipeline.Modular;
        _s.Quality = (AiQuality)Math.Max(0, _quality.SelectedIndex);
        _s.SpeechRecognitionMode = Math.Max(0, _speechMode.SelectedIndex);
        _s.WhisperAccurate = _whisperModel.SelectedIndex != 1;
        _s.KeepMicReady = _keepMicReady.IsChecked == true;
        _s.VoiceEngine = (VoiceEngine)Math.Max(0, _voiceEngine.SelectedIndex);
        _s.AutoUpdate = _autoUpdate.IsChecked == true;
        _s.Units = (TruckingAdvisor.Shared.UnitPreference)Math.Max(0, _units.SelectedIndex);
        _s.AnnounceFines = _announceFines.IsChecked == true;
        _s.InstallUpdatesOnExit = _updateOnExit.IsChecked == true;
        _company.Headquarters = _hq.Text.Trim();
        if (!string.IsNullOrWhiteSpace(_dispatcherName.Text)) _company.DispatcherName = _dispatcherName.Text.Trim();
        if (EnumPicker.TryGet(_mode, out ConversationTimingMode m)) _s.ConversationMode = m;
        if (EnumPicker.TryGet(_coDriver, out CoDriverPersonality cd)) _s.CoDriver = cd;
        if (EnumPicker.TryGet(_dispatch, out DispatchContactLevel dl)) _s.DispatchContact = dl;
        if (int.TryParse(_maxUnsolicited.Text, NumberStyles.Integer, inv, out var mu)) _s.MaxUnsolicitedPerHour = Math.Clamp(mu, 0, 120);
        _s.RememberConversations = _remember.IsChecked == true;
        _s.CleanAudio = _clean.IsChecked == true;
        // Nothing selected = the saved device isn't plugged in right now: keep the choice.
        if (_radioOut.SelectedIndex >= 0) _s.RadioOutputDevice = _radioOut.SelectedIndex - 1;
        if (_dispatchOut.SelectedIndex >= 0) _s.DispatcherOutputDevice = _dispatchOut.SelectedIndex - 1;
        if (_advisorOut.SelectedIndex >= 0) _s.AdvisorOutputDevice = _advisorOut.SelectedIndex - 1;
        if (_micDevice.SelectedIndex >= 0) _s.MicrophoneDevice = _micDevice.SelectedIndex;
        _s.RadioVolume = (float)_radioVol.Value;
        _s.DispatcherVolume = (float)_dispatchVol.Value;
        _s.AdvisorVolume = (float)_advisorVol.Value;
        _s.GlobalAiEnabled = _enabled.IsChecked == true;
        if (_router is not null) { _s.FreeAiFirst = _freeFirst.IsChecked == true; _s.CloudflareAccountId = _cloudflareId.Text.Trim(); }
        _s.MicrophoneEnabled = _mic.IsChecked == true;
        if (EnumPicker.TryGet(_activity, out RadioActivitySetting a)) _s.RadioActivity = a;
        if (int.TryParse(_maxTokens.Text, NumberStyles.Integer, inv, out var mt)) _s.MaxResponseTokens = Math.Clamp(mt, 32, 1000);
        if (int.TryParse(_requestLimit.Text, NumberStyles.Integer, inv, out var rl)) _s.DailyRequestLimit = Math.Max(0, rl);
        _s.Rating = _rating.SelectedIndex == 1 ? RadioRating.RRated : RadioRating.TvFriendly;
        _s.ConversationWriter = (ConversationWriter)Math.Max(0, _writer.SelectedIndex);
        _s.DeepSeekInputPricePerMillionTokens = Dec(_dsPriceIn.Text, _s.DeepSeekInputPricePerMillionTokens);
        _s.DeepSeekOutputPricePerMillionTokens = Dec(_dsPriceOut.Text, _s.DeepSeekOutputPricePerMillionTokens);
        _s.DailySpendLimitUsd = Dec(_spendLimit.Text, _s.DailySpendLimitUsd);
        _s.ChatInputPricePerMillionTokens = Dec(_priceIn.Text, _s.ChatInputPricePerMillionTokens);
        _s.ChatOutputPricePerMillionTokens = Dec(_priceOut.Text, _s.ChatOutputPricePerMillionTokens);
        _s.SpeechToTextPricePerMinute = Dec(_priceStt.Text, _s.SpeechToTextPricePerMinute);
        _s.TextToSpeechPricePerMillionChars = Dec(_priceTts.Text, _s.TextToSpeechPricePerMillionChars);
        _s.Save();
        DialogResult = true;
    }

    private static Slider Vol() => new() { Minimum = 0, Maximum = 1, SmallChange = 0.05, LargeChange = 0.1 };

    private static string NonEmpty(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static decimal Dec(string text, decimal fallback) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d >= 0 ? d : fallback;

    private static TextBlock Header(string text) => new()
    {
        Text = text, FontWeight = FontWeights.Bold, Foreground = Brushes.Orange, Margin = new Thickness(0, 12, 0, 6)
    };

    private static FrameworkElement Indent(FrameworkElement e)
    {
        e.Margin = new Thickness(150, 2, 0, 2);
        return e;
    }

    private static FrameworkElement Row(string label, Control input)
    {
        var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var tb = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 6, 0) };
        Grid.SetColumn(input, 1);
        grid.Children.Add(tb);
        grid.Children.Add(input);
        return grid;
    }

    private static Button Button(string text, RoutedEventHandler onClick)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 0) };
        b.Click += onClick;
        return b;
    }
}
