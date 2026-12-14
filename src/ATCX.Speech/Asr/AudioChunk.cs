namespace ATCX.Speech.Asr;

/// <summary>One timestamped PCM/audio packet supplied by the platform microphone adapter.</summary>
public sealed record AudioChunk(
    ReadOnlyMemory<byte> Data,
    string ContentType,
    int SampleRate,
    int Channels,
    DateTimeOffset CapturedAt)
{
    public void Validate()
    {
        if (Data.IsEmpty) throw new ArgumentException("Audio chunk cannot be empty.", nameof(Data));
        if (string.IsNullOrWhiteSpace(ContentType)) throw new ArgumentException("Audio content type is required.", nameof(ContentType));
        if (SampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(SampleRate));
        if (Channels <= 0) throw new ArgumentOutOfRangeException(nameof(Channels));
    }
}
