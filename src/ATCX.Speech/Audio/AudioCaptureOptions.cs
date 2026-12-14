namespace ATCX.Speech.Audio;

/// <summary>PCM format and buffering settings for live microphone capture.</summary>
public sealed record AudioCaptureOptions(
    int SampleRate = 16000,
    int Channels = 1,
    int BitsPerSample = 16,
    int BufferMilliseconds = 100,
    int? DeviceNumber = null)
{
    public void Validate()
    {
        if (SampleRate is < 8000 or > 48000)
            throw new ArgumentOutOfRangeException(nameof(SampleRate), "Sample rate must be between 8000 and 48000 Hz.");
        if (Channels is not (1 or 2))
            throw new ArgumentOutOfRangeException(nameof(Channels), "Only mono or stereo capture is supported.");
        if (BitsPerSample != 16)
            throw new ArgumentOutOfRangeException(nameof(BitsPerSample), "Microphone capture currently requires 16-bit PCM.");
        if (BufferMilliseconds is < 20 or > 500)
            throw new ArgumentOutOfRangeException(nameof(BufferMilliseconds), "Buffer duration must be between 20 and 500 ms.");
        if (DeviceNumber is < 0)
            throw new ArgumentOutOfRangeException(nameof(DeviceNumber), "Device number cannot be negative.");
    }
}
