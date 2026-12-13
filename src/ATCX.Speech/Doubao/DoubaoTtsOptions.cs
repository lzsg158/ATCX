namespace ATCX.Speech.Doubao;

/// <summary>
/// Configuration for Volcano Engine Doubao Speech TTS.
/// Populate ApiKey via environment variable or a secret store; never commit it.
/// </summary>
public sealed class DoubaoTtsOptions
{
    public const string SectionName = "Speech:Doubao";

    public string ApiKey { get; set; } = string.Empty;
    public string ResourceId { get; set; } = "seed-tts-2.0";
    public string Model { get; set; } = "seed-tts-2.0-standard";

    // Voice IDs must be selected from the voices enabled in the user's Volcano Engine console.
    public string MandarinVoiceId { get; set; } = string.Empty;
    public string EnglishVoiceId { get; set; } = string.Empty;

    public bool UseStreaming { get; set; } = true;
    public double DefaultSpeed { get; set; } = 1.0;
}
