using System.Runtime.CompilerServices;
using System.Threading.Channels;
using ATCX.Speech.Asr;
using ATCX.Speech.Audio;
using NAudio.Wave;

namespace ATCX.Audio.Windows;

/// <summary>
/// Streams real Windows microphone PCM frames through NAudio. Frames are copied out of
/// NAudio's reusable callback buffer before being exposed to consumers.
/// </summary>
public sealed class WindowsMicrophoneCapture : IAudioInput
{
    private const int QueuedFrameLimit = 8;

    public static IReadOnlyList<MicrophoneDeviceInfo> GetDevices()
    {
        var devices = new List<MicrophoneDeviceInfo>(WaveIn.DeviceCount);
        for (var index = 0; index < WaveIn.DeviceCount; index++)
        {
            var capabilities = WaveIn.GetCapabilities(index);
            devices.Add(new MicrophoneDeviceInfo(index, capabilities.ProductName, capabilities.Channels));
        }
        return devices;
    }

    public async IAsyncEnumerable<AudioChunk> CaptureAsync(
        AudioCaptureOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        options ??= new AudioCaptureOptions();
        options.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        var channel = Channel.CreateBounded<AudioChunk>(new BoundedChannelOptions(QueuedFrameLimit)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });

        using var microphone = new WaveInEvent
        {
            WaveFormat = new WaveFormat(options.SampleRate, options.BitsPerSample, options.Channels),
            BufferMilliseconds = options.BufferMilliseconds
        };
        if (options.DeviceNumber.HasValue)
            microphone.DeviceNumber = options.DeviceNumber.Value;

        microphone.DataAvailable += (_, eventArgs) =>
        {
            if (eventArgs.BytesRecorded <= 0) return;
            var copy = new byte[eventArgs.BytesRecorded];
            Buffer.BlockCopy(eventArgs.Buffer, 0, copy, 0, eventArgs.BytesRecorded);
            if (!channel.Writer.TryWrite(new AudioChunk(copy, "audio/pcm", options.SampleRate,
                options.Channels, DateTimeOffset.UtcNow)))
            {
                // Never silently discard speech: fail the capture stream if the consumer falls behind.
                channel.Writer.TryComplete(new InvalidOperationException(
                    "Microphone audio backlog exceeded the bounded queue; recognition was stopped to avoid losing speech."));
            }
        };
        microphone.RecordingStopped += (_, eventArgs) =>
            channel.Writer.TryComplete(eventArgs.Exception);

        var started = false;
        try
        {
            microphone.StartRecording();
            started = true;
            await foreach (var chunk in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                yield return chunk;
        }
        finally
        {
            if (started)
            {
                try { microphone.StopRecording(); }
                catch (InvalidOperationException) { /* Device already stopped. */ }
            }
            channel.Writer.TryComplete();
        }
    }
}

/// <summary>Metadata for a Windows recording endpoint.</summary>
public sealed record MicrophoneDeviceInfo(int DeviceNumber, string ProductName, int Channels);
