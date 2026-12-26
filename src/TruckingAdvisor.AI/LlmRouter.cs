using TruckingAdvisor.Shared.Interfaces;

namespace TruckingAdvisor.AI;

/// <summary>
/// Picks the AI for each job, the way SimCast's booth does: replies to the player go to the main AI on the quickest
/// good model; the truckers' conversations among themselves go to a second AI when there is one (Automatic = DeepSeek)
/// on the strongest writer, so both run side by side. Free AI services come before the paid ones when the player wants
/// that (<see cref="AiSettings.FreeAiFirst"/>), otherwise after them. If one fails, the next one answers.
/// </summary>
public sealed class LlmRouter : IJobLlmClient
{
    private readonly OpenAiClientService _openAi;
    private readonly DeepSeekClient _deepSeek;
    private readonly AiSettings _settings;
    private readonly Dictionary<LlmJob, string> _last = new();

    public LlmRouter(OpenAiClientService openAi, DeepSeekClient deepSeek, AiSettings settings, IReadOnlyList<FreeAiClient>? free = null)
    {
        _openAi = openAi;
        _deepSeek = deepSeek;
        _settings = settings;
        Free = free ?? Array.Empty<FreeAiClient>();
    }

    /// <summary>After this long no further AI is asked for a reply.</summary>
    public TimeSpan ReplyPatience { get; set; } = TimeSpan.FromSeconds(25);

    public DeepSeekClient DeepSeek => _deepSeek;
    public IReadOnlyList<FreeAiClient> Free { get; }
    public bool IsAvailable => _openAi.IsAvailable || _deepSeek.IsAvailable || Free.Any(f => f.IsAvailable);

    public Task<LlmResult?> CompleteAsync(string systemPrompt, string userPrompt, int maxOutputTokens, CancellationToken cancellationToken) =>
        CompleteAsync(systemPrompt, userPrompt, maxOutputTokens, LlmJob.Reply, cancellationToken);

    /// <summary>Providers in the order they're tried for a job (free ones only when they can answer now).</summary>
    public IReadOnlyList<string> Order(LlmJob job)
    {
        var writer = job == LlmJob.Reply ? ConversationWriter.OpenAI : _settings.ConversationWriter;
        bool deepSeekFirst = writer == ConversationWriter.DeepSeek ||
                             writer == ConversationWriter.Automatic && _deepSeek.IsAvailable && _openAi.IsAvailable; // a second AI alongside
        var paid = deepSeekFirst ? new[] { "DeepSeek", "OpenAI" } : new[] { "OpenAI", "DeepSeek" };
        // Groq is the quickest, so it leads when the player is waiting for an answer.
        var free = Free.Where(f => f.IsAvailable)
            .OrderByDescending(f => job == LlmJob.Reply && f.Provider.Id == AiLlmProvider.Groq)
            .Select(f => f.Provider.Name).ToList();
        // Naming OpenAI or DeepSeek as the conversation writer is a choice of its own.
        bool freeFirst = _settings.FreeAiFirst && (job == LlmJob.Reply || writer == ConversationWriter.Automatic);
        return freeFirst ? free.Concat(paid).ToList() : paid.Concat(free).ToList();
    }

    public async Task<LlmResult?> CompleteAsync(string systemPrompt, string userPrompt, int maxOutputTokens, LlmJob job, CancellationToken cancellationToken)
    {
        var kind = job == LlmJob.Conversation ? LlmJobKind.Conversation : LlmJobKind.Reply;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        foreach (var provider in Order(job))
        {
            // Someone is waiting for an answer: rather an offline line than a long silence while one AI after another fails.
            if (job == LlmJob.Reply && waited.Elapsed > ReplyPatience) break;
            var free = Free.FirstOrDefault(f => f.Provider.Name == provider);
            LlmResult? result = !Available(provider) ? null
                : free is not null ? await free.CompleteAsync(systemPrompt, userPrompt, maxOutputTokens, kind, cancellationToken)
                : provider == "DeepSeek" ? await _deepSeek.CompleteAsync(systemPrompt, userPrompt, maxOutputTokens, kind, cancellationToken)
                : await _openAi.CompleteAsync(systemPrompt, userPrompt, maxOutputTokens, kind, cancellationToken);
            if (result is null) continue;
            string model = free is not null ? free.LastModel : provider == "DeepSeek" ? _deepSeek.LastModel : _openAi.LastModel(kind);
            string used = $"{provider} {model}".Trim();
            lock (_last) _last[job] = used;
            if (job == LlmJob.Conversation) _settings.ConversationModel = used;
            return result;
        }
        return null;
    }

    private bool Available(string provider) => provider switch
    {
        "OpenAI" => _openAi.IsAvailable,
        "DeepSeek" => _deepSeek.IsAvailable,
        _ => Free.FirstOrDefault(f => f.Provider.Name == provider)?.IsAvailable == true
    };

    public string LastUsed(LlmJob job)
    {
        lock (_last) return _last.TryGetValue(job, out var s) ? s : "";
    }

    /// <summary>Who will do this job right now, for display.</summary>
    public string Planned(LlmJob job) => Order(job).FirstOrDefault(Available) ?? "offline lines";
    /// <summary>Who will write conversations right now (before the first one), for Settings.</summary>
    public string PlannedConversationWriter() => Planned(LlmJob.Conversation);
}
