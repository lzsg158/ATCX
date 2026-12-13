namespace ATCX.Speech.Doubao;

/// <summary>Runtime configuration for Volcano Engine Doubao Speech TTS.</summary>
public sealed class DoubaoTtsOptions
{
    public const string ApiKeyEnvironmentVariable = "ATCX_SPEECH_DOUBAO_API_KEY";
    public const string ResourceIdEnvironmentVariable = "ATCX_SPEECH_DOUBAO_RESOURCE_ID";
    public const string MandarinVoiceEnvironmentVariable = "ATCX_SPEECH_DOUBAO_MANDARIN_VOICE_ID";
    public const string MandarinMaleVoiceEnvironmentVariable = "ATCX_SPEECH_DOUBAO_MANDARIN_MALE_VOICE_ID";
    public const string EnglishVoiceEnvironmentVariable = "ATCX_SPEECH_DOUBAO_ENGLISH_VOICE_ID";

    public string ApiKey { get; init; } = string.Empty;
    public string ResourceId { get; init; } = "seed-tts-2.0";
    public string Model { get; init; } = "seed-tts-2.0-standard";
    public string MandarinVoiceId { get; init; } = "zh_female_tianmeitaozi_uranus_bigtts";
    public string MandarinMaleVoiceId { get; init; } = "zh_male_dayi_uranus_bigtts";
    public string EnglishVoiceId { get; init; } = string.Empty;
    public string OutputFormat { get; init; } = "mp3";
    public int SampleRate { get; init; } = 24000;

    public static DoubaoTtsOptions FromEnvironment() => new()
    {
        ApiKey = Environment.GetEnvironmentVariable(ApiKeyEnvironmentVariable) ?? string.Empty,
        ResourceId = Environment.GetEnvironmentVariable(ResourceIdEnvironmentVariable) ?? "seed-tts-2.0",
        MandarinVoiceId = Environment.GetEnvironmentVariable(MandarinVoiceEnvironmentVariable)
            ?? "zh_female_tianmeitaozi_uranus_bigtts",
        MandarinMaleVoiceId = Environment.GetEnvironmentVariable(MandarinMaleVoiceEnvironmentVariable)
            ?? "zh_male_dayi_uranus_bigtts",
        EnglishVoiceId = Environment.GetEnvironmentVariable(EnglishVoiceEnvironmentVariable) ?? string.Empty
    };

    public void Validate(bool requireCredentials = true)
    {
        if (requireCredentials && string.IsNullOrWhiteSpace(ApiKey))
            throw new InvalidOperationException($"Missing API key. Set {ApiKeyEnvironmentVariable}.");
        if (string.IsNullOrWhiteSpace(ResourceId))
            throw new InvalidOperationException("Doubao resource ID cannot be empty.");
        if (OutputFormat is not ("mp3" or "pcm" or "ogg_opus" or "wav"))
            throw new InvalidOperationException("Unsupported Doubao audio format.");
        if (SampleRate <= 0)
            throw new InvalidOperationException("Sample rate must be positive.");
    }
}
