namespace ATCX.Speech.Asr;

/// <summary>Provider-neutral streaming ASR contract. Implementations must report genuine provider output only.</summary>
public interface IAsrProvider
{
    string Name { get; }

    IAsyncEnumerable<AsrProviderUpdate> RecognizeAsync(
        IAsyncEnumerable<AudioChunk> audio,
        AsrRequestOptions options,
        CancellationToken cancellationToken = default);
}

/// <summary>Language hint is advisory; providers may return a detected language for every update.</summary>
public sealed record AsrRequestOptions(
    string? LanguageHint = null,
    string? SessionId = null,
    string? CallsignHint = null,
    IReadOnlyList<string>? Keywords = null);

/// <summary>Unnormalized response received from a real ASR provider.</summary>
public sealed record AsrProviderUpdate(
    string Text,
    string? LanguageTag,
    double? Confidence,
    bool IsFinal,
    DateTimeOffset? ProviderTimestamp = null);
