using TruckingAdvisor.Shared.Interfaces;

namespace TruckingAdvisor.AI;

/// <summary>
/// Hands the radio the first paid voice service that is switched on for the chosen voice engine
/// (OpenAI or ElevenLabs). Each service checks the engine itself, so at most one answers.
/// Returns null when none can speak, and the radio falls back to free voices.
/// </summary>
public sealed class TextToSpeechRouter : ITextToSpeech
{
    private readonly ITextToSpeech[] _engines;

    public TextToSpeechRouter(params ITextToSpeech[] engines) => _engines = engines;

    public bool IsAvailable => _engines.Any(e => e.IsAvailable);

    public async Task<byte[]?> SynthesizeAsync(string text, string voiceId, CancellationToken cancellationToken)
    {
        foreach (var engine in _engines)
        {
            if (!engine.IsAvailable) continue;
            var audio = await engine.SynthesizeAsync(text, voiceId, cancellationToken);
            if (audio is { Length: > 0 }) return audio;
        }
        return null;
    }
}
