using System.IO;
using NAudio.Wave;
using ATCX.Speech.Audio;

namespace ATCX.Audio.Windows;

internal static class WindowsRadioFilter
{
    /// <summary>Decode to bounded mono PCM before calling the shared radio filter.</summary>
    public static RawSourceWaveStream Apply(WaveStream decoded, RadioEffectSettings settings, CancellationToken token)
    {
        var pcm = decoded.ToSampleProvider();
        var rate = pcm.WaveFormat.SampleRate;
        var channels = pcm.WaveFormat.Channels;
        if (rate is < 8000 or > 192000 || channels is < 1 or > 2)
            throw new InvalidDataException("Unsupported simulation radio audio format.");
        const int seconds = 45;
        var scratch = new float[1024 * channels];
        var samples = new List<short>();
        int read;
        while ((read = pcm.Read(scratch, 0, scratch.Length)) != 0)
        {
            token.ThrowIfCancellationRequested();
            if (read % channels != 0 || samples.Count + read / channels > seconds * rate)
                throw new InvalidDataException("Simulation radio audio exceeds the frame or duration limit.");
            for (var i = 0; i < read; i += channels)
            {
                var mono = channels == 1 ? scratch[i] : (scratch[i] + scratch[i + 1]) / 2;
                if (!float.IsFinite(mono)) throw new InvalidDataException("Invalid simulation radio sample.");
                samples.Add((short)Math.Round(Math.Clamp(mono, -1, 1) * short.MaxValue));
            }
        }
        token.ThrowIfCancellationRequested();
        if (samples.Count == 0) throw new InvalidDataException("No decoded simulation radio samples.");
        var output = RadioAudioEffects.ProcessPcm16(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(samples), rate, settings);
        var buffer = new byte[output.Length * sizeof(short)];
        Buffer.BlockCopy(output, 0, buffer, 0, buffer.Length); // Windows PCM is little-endian.
        token.ThrowIfCancellationRequested();
        return new RawSourceWaveStream(new MemoryStream(buffer, writable: false), new WaveFormat(rate, 16, 1));
    }
}
