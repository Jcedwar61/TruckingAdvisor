# TruckingAdvisor

A Windows companion app for **American Truck Simulator** and **Euro Truck Simulator 2**, grown out of [SimCoach](https://github.com/Jcedwar61/SimCoach). It reads live game telemetry, coaches your driving, scores each delivery, tracks your career, and adds an AI-powered CB radio with recurring trucker characters.

Everything except the AI radio works offline with no account. If AI is off or unavailable, the radio falls back to short offline lines and nothing else is affected.

![Dashboard and CB radio](https://raw.githubusercontent.com/Jcedwar61/TruckingAdvisor/ci-screenshots/dashboard.png)

<sub>Screenshots are rendered automatically from the latest build using demo data. More: [career](https://raw.githubusercontent.com/Jcedwar61/TruckingAdvisor/ci-screenshots/career.png) · [CB contacts](https://raw.githubusercontent.com/Jcedwar61/TruckingAdvisor/ci-screenshots/contacts.png) · [statistics](https://raw.githubusercontent.com/Jcedwar61/TruckingAdvisor/ci-screenshots/statistics.png)</sub>

## Quick start

1. Download **TruckingAdvisor-Setup-3.11.1.exe** from the [latest release](https://github.com/Jcedwar61/TruckingAdvisor/releases/latest) and run it. It installs for your Windows account only (no admin prompt) and needs 64-bit Windows 10 or 11. .NET doesn't need to be installed.
   - Windows SmartScreen may warn because the installer isn't code-signed: choose **More info > Run anyway**.
2. Start TruckingAdvisor. It searches every drive for American Truck Simulator (and ETS2): Steam's registry entries and library list, Windows' installed-programs list, and common folders like `D:\SteamLibrary`. If the telemetry plugin is missing it offers to install it. If the game isn't found, **Install Telemetry Plugin** lets you pick the game folder.
3. Start ATS. The header shows **CONNECTED TO ATS** once data flows.
4. Optional: **AI & Radio Settings** → enable AI, set up a free service under **Free AI** (or paste your own OpenAI, DeepSeek or ElevenLabs key), turn on the microphone, set your CB handle.

No game handy? Use the **TruckingAdvisor (demo data)** Start-menu shortcut. Demo values are clearly bannered and never saved.

The window can be resized and maximized (drag the divider between the dashboard and the radio), and it remembers its size and position. **Move/Resize HUD** unlocks the in-game overlay so you can drag and resize it; lock it again for click-through play.

## Features

| Area | What you get |
| :--- | :--- |
| Dashboard | Speed and posted limit (turns red when over), RPM, gear, cruise, fuel %, range, average MPG, air pressure, water temp, delivery progress, game time, rest timer. Unknown values show `--`. |
| Driving coach | Speeding tiers (1–5 / 6–10 / 11+ over), harsh braking, aggressive throttle, over-revving (based on your engine's max RPM), parking brake while rolling, low air while moving, overheating, critical fuel, serious damage. Deterministic rules with cooldowns. |
| Audio priority | One voice at a time. Critical alerts cut off radio chatter; normal messages wait while the radio is busy. |
| Deliveries | Detects job start, cargo attached, underway, trailer dropped, delivered, cancelled, and starting mid-delivery. Distance from the odometer, fuel from the tank, damage as the increase during the trip. |
| Scoring | 10 categories, normalized per 100 miles; ratings from Needs Improvement to Legendary Trucker. Delivery report as text, JSON or CSV. |
| Career & company | Your company's miles, deliveries, damage-free rate, in-game income, MPG and cities, plus XP levels (Rookie Driver to Legendary Trucker), 8 achievements and 4 company milestones with progress, personal insights from your history, and MPG per truck. Starts at zero and only counts trips this app recorded. |
| Fuel & maintenance | Low-fuel and range-to-destination advice, MPG vs. last trip, engine/trailer damage, service due (from your service log), rest reminders, deadline risk from the navigation estimate. Real-time session length is shown next to the game's rest timer. |
| Co-driver | Onboard voice with 5 personalities (Professional, Friendly, Old-School Trucker, Strict Instructor, Minimal). Critical warnings stay plain in every personality; Minimal only speaks serious ones. No radio effects, so it never sounds like the CB. |
| CB radio | Channels 19, 9, 17, 21, 25 and 30 (dispatch). Hold push-to-talk (Left Alt by default, or any key or wheel button you bind) or type. Fifteen recurring truckers, each with their own backstory, voice and opinions, plus up to six generated ones. Any of them will start a conversation on their own about whatever is on their mind, in real trucker talk (some swearing). They remember you, mention each other (radio gossip), and relationships grow from Stranger to Old Friend based on conversation quality and coming back over days. Conversation modes (Brief, Natural, Chatty, Quiet, Immersive), background chatter levels, an hourly cap on unprompted calls, relaxed truck-stop talk when you're parked, AI-to-AI exchanges in one API call, CB audio filter with a clean-audio option. CB Contacts tab shows each trucker and what they remember; you can make them forget. |
| Dispatcher | A named dispatcher (default "Sarah") who briefs you on new loads, checks in at your chosen frequency, and calls about approaching the destination, low fuel vs. distance, rest, new damage and deadline risk, then wraps up each delivery. Dispatch and CB truckers don't share what you told the other. |
| Controls | **More > Controls & Key Bindings**: every function can be bound to keyboard keys and to buttons or D-pads on a wheel, button box, joystick or gamepad, several per function. Includes push-to-talk (hold), next/previous channel (scrolls through the channels), dispatch check-in, Quiet 30 min, radio volume, mute, repeat, fuel and distance reports, HUD and channel picker. Controllers are read in the background without taking them from the game. |
| Map | **Map** tab: a map that draws itself from the roads you drive, per game (ATS and ETS2), in every DLC region and map mod. Learned cities, your destination (if you've been there), your truck; pan, zoom, follow. Optional HUD mini-map. Nothing is taken from the game's files. |
| Real places | After deliveries in two cities, the game map is matched to real geography (Natural Earth, public domain, bundled). The header, the Map tab and the AI truckers then know the real-world area: town, state or country, probable highway and the next town ahead, always marked as an estimate. |
| Money & events | Game pay and XP, fines (with the offence), tolls, ferry/train fares, cancellation penalties and refuels, from the telemetry plugin. Reports and the trip list show net income. |
| Units | Auto (ATS imperial, ETS2 metric), Imperial or Metric, everywhere including speech. |
| Diagnostics | Log file (scrubbed of personal details), **More > Copy Diagnostics**, **More > Record a Session** (raw telemetry for bug reports; replay with `--replay file`). |
| Speech recognition | Whisper on your PC (free, offline, private; one-time model download) or OpenAI with AI on. Mic stays ready so first words aren't clipped; silence is never sent; your handle, truckers, cities and CB slang are recognized. **Settings > Test microphone**. |
| Voices | **On-device voices**, free and offline after one one-time download: Supertonic (10 voices) or Kokoro (54 voices, the more natural of the two, one per character). Also Free Microsoft neural voices, Windows voices, OpenAI voices with your key, or **ElevenLabs** voices with your ElevenLabs key (the most lifelike; each character is matched to their own voice on your account). Each trucker, dispatch and the co-driver has their own voice, and every line is levelled to the same loudness. **Settings > Test voices** plays a sample. |
| Free AI | **Settings > Free AI**: Google Gemini, Groq, Cloudflare Workers AI, NVIDIA, Z.ai, Cohere, SambaNova and OpenRouter with a free key from their website, or Ollama and LM Studio on your own PC. Set up as many as you like: when one runs out of its free allowance the next one answers, then your paid keys, then the offline lines. See [Free AI](#free-ai). |
| AI models | Nothing to pick: choose **AI quality** (Economy / Balanced / Best); built-in model lists, automatic fallback if a model is unavailable. Each job gets its own model: the quickest for replies to you, the strongest writer for the truckers' conversations. |
| Trucker conversations | With AI on, the truckers talk to each other in real back-and-forth conversations, each reply building on the last (stories, questions, friendly arguments, the road you're on), and sometimes chime in after one answers you. Push-to-talk cuts in any time. Optional **DeepSeek** key: DeepSeek writes the conversations while OpenAI answers you, each covering for the other. Free AI services do both jobs. |
| Radio language | **R-rated** by default (uncensored: heavy swearing, raunchy and dark humour; only slurs/hate and anything involving minors are off limits) or **TV-friendly** (clean, for family or streaming), for every AI voice. Settings > Radio language, or bind it to a wheel button. |
| Twitch chat on the CB | **More > Twitch, Overlay, SimHub & Convoy**. Viewers type `!cb`, `!dispatch`, `!mechanic` or `!safety` with a message (or redeem a Channel Points reward) and an AI trucker or crew member answers on your radio, out loud, with your live truck data. No Twitch login or token. Cooldowns, sub-only mode, blocked words. Works with AI off too. |
| Stream overlay | An OBS / Streamlabs Browser Source (`http://localhost:8789/overlay`) listing the chat commands with a live cooldown, plus a CB radio banner while a viewer is on the air. |
| SimHub dashboards | For [SimHub](https://www.simhubdash.com/): a 1280 x 720 dashboard (SimHub's own speed, limit, gear, RPM, fuel and telltales beside TruckingAdvisor's live panel: driver score, delivery, CB radio, coaching, career), and a **triple-screen set** for DDUs with two round screens either side of a 4" one (such as the DaSIMSIMMA triple). TruckingAdvisor's SimHub plugin shows the triple set automatically while TruckingAdvisor runs and puts your own dashboards back when it closes. See [SimHub dashboards](#simhub-dashboards). |
| Convoy CB | One friend clicks **Generate code** and shares it; everyone running TruckingAdvisor types that code and shares one AI radio: everyone sees each other's lines and hears the same AI reply. End-to-end encrypted through the free ntfy.sh relay; all PCs need TruckingAdvisor 3.9.1 or later. |
| Guide | **F1**, the **?** button or **More > User Guide**: searchable help for every feature, voice command and CB tip, with your own key and wheel bindings. |
| Updates | Checks GitHub releases in the background, downloads new versions and verifies them against the published SHA-256 checksum, then offers **Restart & update** in a quiet banner (or installs when you close the app). **More > Check for Updates** checks now; **Settings > Updates** turns it off. |
| Voice commands | Say "TruckingAdvisor, ..." to switch channels, call dispatch, ask fuel range or distance left, change radio volume, mute/unmute or repeat. Introduce yourself on the radio ("call me Highway Ghost") and the app offers to save your handle. |
| HUD overlay | Small click-through, always-on-top panel (F8). Unlock it to drag and resize (text scales), choose which rows it shows (speed, limit, fuel, range, remaining, score, location, grade ahead, radio) and its opacity. A CB channel picker sits under it: click it to pick a channel, or press `[` / `]` in game to step through channels (the list pops open briefly so you can see where you landed). The picker takes clicks but never takes focus from the game. Works over the game in borderless/windowed mode. |
| Statistics & exports | Trend charts for driver score, MPG, coaching events per 100 miles and trip distance. Export a trip as PDF, a shareable PNG report card, JSON or text; all trips as CSV or PDF. |
| Look & layout | Themes (Midnight, Charcoal, Slate Light) and accent colors; reorder or hide dashboard widgets and individual gauges (Layout & Theme). Resizable window with a draggable divider. |
| Learned location & grades | The game doesn't report your city or the road ahead, so TruckingAdvisor learns them from your own driving: city positions from where your jobs start and end (shown as "in/near Denver, CO"), and steep downgrades you've driven, so it warns you when you're heading toward one again. Unknown places stay unknown. |

### About the radio

The truckers are simulated radio characters. ATS doesn't expose nearby traffic, so they never claim to see you, traffic, police or weather. They only mention your load, fuel or speed when the game reported it.

## Streaming on Twitch

1. Open **More > Twitch, Overlay, SimHub & Convoy**, tick **Let Twitch chat talk on the CB radio**, type your channel name and click **Save & apply**. No login or token is needed: chat is only read.
2. In OBS (or Streamlabs), add a **Browser Source**: URL `http://localhost:8789/overlay`, width 1920, height 1080. It shows viewers the commands and pops up a CB radio banner while someone is on the air. Use `/overlay/commands` or `/overlay/banner` for separate sources, `?pos=br` to move the panel, `?mode=ticker` for a compact strip.
3. Optional: create a Channel Points reward named **Key Up on Channel 19** with "Require viewer to enter text" ticked. Redeem it once, then click **Use the last redeemed reward** in the Stream window: redeeming that reward skips the cooldown and the subscriber-only rule. Other rewards count as ordinary chat commands.
4. Click **Play a test call** to hear it and see the overlay react.

| Chat command | Who answers |
| :--- | :--- |
| `!cb <message>` (`!ch19`, `!breaker`) | A trucker on the channel |
| `!dispatch <message>` | Your company dispatcher |
| `!mechanic <message>` (`!shop`) | Hank, the shop mechanic: engine, tires, frame |
| `!safety <message>` (`!hos`) | Dana, the safety officer: speed, rest, fuel |

With AI on, replies come from your AI. With AI off they come from a built-in responder that answers about fuel, wear, speed, load, rest and location with your real numbers.

**Convoy:** friends who also run TruckingAdvisor tick **Join a convoy** and type the same code (one of you makes it with **Generate code**: 16 letters and digits; codes need at least 12). Lines said on the CB show on everyone's radio on that channel, and one shared AI answers everybody (one PC answers for the AI; tick **This PC answers** on one, or let the app pick). Traffic is encrypted and relayed through ntfy.sh, which allows a few hundred messages a day per PC; set your own ntfy server if you need more.

## SimHub dashboards

Open **More > Twitch, Overlay, SimHub & Convoy** and tick **Serve the SimHub panel** (it shares the overlay's port, 8789 by default).

- **One screen, tablet or phone:** **Add the dashboard to SimHub** hands the `TruckingAdvisor` dashboard (1280 x 720) to SimHub, which asks to import it. The left side is SimHub's own gauges; the right side is TruckingAdvisor's panel in SimHub's web view. The panel also opens in any browser at `http://localhost:8789/simhub`.
- **Triple-screen DDU** (two 3.4" round VoCore screens and a 4" one, such as the DaSIMSIMMA triple): **Add the triple-screen set to SimHub** imports `TruckingAdvisor Triple Left` (speed ring, limit, cruise, driver score), `Triple Center` (portrait 480 x 800: CB channel and last line heard, driver score, delivery progress, warnings) and `Triple Right` (RPM and fuel rings, gear, park brake and air, CB channel), and installs TruckingAdvisor's SimHub plugin into SimHub's folder (Windows asks for permission once). Restart SimHub and enable the plugin when asked.
- **Automatic switching:** while TruckingAdvisor runs, the plugin shows the triple set on the round screens and the 4" screen; a few seconds after TruckingAdvisor closes it restores the dashboards they showed before (also if SimHub is closed or crashes in between). **Swap the round screens** fixes left and right; if the portrait centre dashboard shows sideways, set the 4" screen's rotation in SimHub (Devices > the screen > Rotation); untick the automatic switch to choose dashboards yourself.

Truck readouts come from SimHub's own ATS / ETS2 telemetry, so they keep working with TruckingAdvisor closed. The triple dashboards use only SimHub's own items and read TruckingAdvisor's data with SimHub's `downloadstringasync` from `http://localhost:8789/simhub/dash.json`. The plugin logs what it does to `PluginsData\TruckingAdvisor\plugin.log` in SimHub's folder.

## Free AI

Real AI conversations without paying. In **Settings > Free AI** pick a service, get a key at the address shown, paste it, press **Save key**, tick **Enable AI** and save.

| Service | Good to know |
| :--- | :--- |
| Google Gemini | Best to start with. Google account, no card. Leave billing off for that key's project. |
| Groq | Quickest answers; small daily allowance. |
| Cloudflare Workers AI | Allowance resets every night. Needs an API token and your account ID. |
| NVIDIA | Developer account; meant for trying models out. |
| Z.ai | Only the free GLM Flash models are used. |
| Cohere | Trial key; about 1,000 answers a month. |
| SambaNova | A couple of dozen answers a day; a backup. |
| OpenRouter | Any free model that is available; quality varies. |
| Ollama, LM Studio | Run on your PC: no key, no limits, nothing leaves it. They share your graphics card with the game. |

The services set these allowances and change them without notice. They may keep what you send or use it to improve their models. They only get text, never your voice: with free AI alone, speech recognition stays on your PC (Whisper), and so can the voices. Free requests count towards the daily request limit, never the spend limit.

## AI setup and cost

Two voice pipelines (AI & Radio Settings): **Modular** (speech-to-text → chat → text-to-speech; cheapest) or **Realtime** (one OpenAI speech-to-speech session; faster and more natural, costs more, falls back to Modular if it fails). App commands still work in both. Without OpenAI, Whisper or Windows' built-in speech recognition on your PC turns your push-to-talk into text, so voice commands and offline radio replies work with no internet. With an OpenAI key and Balanced quality, these are tried first (Economy and Best use other lists, and the app moves on by itself when a model is retired):

| Setting | Default |
| :--- | :--- |
| Chat | `gpt-6.1-terra` |
| Realtime voice (optional) | `gpt-realtime-2.1-mini` |
| Transcription | `gpt-4o-mini-transcribe` |
| Voice | `gpt-4o-mini-tts` (OpenAI ends its voices on 2027-01-06; the free voices take over) |

The app counts every request and token and enforces a daily request limit (default 300) and a daily dollar limit, using built-in price estimates unless you enter your own. Your OpenAI dashboard is the source of truth for billing.

Your key is encrypted with Windows DPAPI. See [SECURITY.md](SECURITY.md).

## Telemetry sources

Requires [RenCloud/scs-sdk-plugin](https://github.com/RenCloud/scs-sdk-plugin) **V.1.12.x** (layout revision 12) in `<game>\bin\win_x64\plugins`. Other revisions are refused with a clear message rather than misread.

| Kind | Fields |
| :--- | :--- |
| Direct (from the game) | Speed, speed limit, RPM, max RPM, gear, throttle/brake/clutch, engine/electric state, parking brake, engine brake, retarder, cruise state and speed, fuel and capacity, average consumption, game range, air/oil pressure (psi), water temp, warning lights, engine/transmission/cabin/chassis/wheel wear, trailer attached and wear, cargo damage, cargo name and mass, origin/destination city and company, planned distance, navigation distance and time, job income, deadline, delivered/cancelled events, world position and heading, odometer, game time, time scale, minutes until rest |
| Calculated by TruckingAdvisor | MPG from game consumption, instant MPG (fuel vs. odometer), range fallback, road grade (from position, approximate), trip distance/fuel/time/averages, damage added during a trip, scores, career stats |
| Not available | Current city and state (the SDK doesn't report them), nearby traffic, weather, road grades ahead. A map integration could add these later. |

## Project layout

```
TruckingAdvisor.sln
src/
  TruckingAdvisor.Shared        models, enums, interfaces
  TruckingAdvisor.Telemetry     shared-memory layout, parser, reader, game finder (any drive), plugin installer
  TruckingAdvisor.Core          driving coach, scoring, trip tracker, career, fuel/maintenance advisor, audio priority
  TruckingAdvisor.AI            OpenAI, DeepSeek and free AI clients, CB radio, personalities, memory/relationships, context builder, usage limits
  TruckingAdvisor.Audio         Windows playback with CB filter, microphone, push-to-talk hook
  TruckingAdvisor.Data          SQLite storage and report exports
  TruckingAdvisor.Presentation  dashboard view-model (no WPF dependency, so it's testable)
  TruckingAdvisor.UI            WPF window, settings dialog, HUD overlay
tests/TruckingAdvisor.Core.Tests
installer/                                Windows installer (NSIS) and build script
Plugins/plugin_manifest.json              pinned telemetry plugin release
```

## Limits

- Location and grade warnings only cover places and roads you've driven with TruckingAdvisor running; there is no game map data.
- Offline speech recognition needs an English speech recognizer installed in Windows and is less accurate than OpenAI.
- The installer isn't code-signed, so SmartScreen shows a warning the first time.
## Troubleshooting

- **Every voice line fails** with `A voice line couldn't be played (Source array type cannot be assigned to destination array type)`: fixed in 3.4.1. NAudio's `SampleToWaveProvider` hands the playback provider a byte buffer aliased as a float array, so `Array.Copy` in the sample provider threw `ArrayTypeMismatchException`. The copy goes through spans now. Test: `dotnet test --filter AudioSinkPlaybackTests`.
- **Too much static, or speech too fast/slow**: **Settings > Voices > On-device voice** is the cleanest and steadiest (no internet, no cost). **Clean audio** in Settings skips the radio filter entirely; the CB filter now hisses only in the pauses, at about a quarter of the old level.
- **No sound at all** but the log looks fine: check **Settings > Audio devices** (each channel can have its own device), the Windows volume mixer for TruckingAdvisor, and whether headphones changed device mid-session. **Settings > Test voices** plays a sample and names the voice that spoke.

