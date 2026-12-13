namespace ATCX.Speech.Audio;

/// <summary>
/// Applies lightweight radio-style effects to mono signed 16-bit PCM audio.
/// Input must already be decoded PCM; compressed MP3 data is not accepted.
/// </summary>
public sealed record RadioEffectSettings(
    bool Enabled = true,
    double BandLimitLowHz = 300,
    double BandLimitHighHz = 3400,
    double NoiseMix = 0.015,
    double OutputGain = 0.85);

public static class RadioAudioEffects
{
    public static short[] ProcessPcm16(ReadOnlySpan<short> input, int sampleRate,
        RadioEffectSettings settings, int noiseSeed = 173)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (sampleRate < 8000 || sampleRate > 192000)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (settings.BandLimitLowHz < 0 || settings.BandLimitHighHz <= settings.BandLimitLowHz
            || settings.BandLimitHighHz >= sampleRate / 2.0)
            throw new ArgumentOutOfRangeException(nameof(settings), "Invalid radio band limits.");
        if (settings.NoiseMix is < 0 or > 0.25 || settings.OutputGain is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(settings), "Noise or gain outside safe range.");

        var output = input.ToArray();
        if (!settings.Enabled) return output;

        // Two one-pole filters approximate the narrow-band radio passband.
        var highPassAlpha = Math.Exp(-2.0 * Math.PI * settings.BandLimitLowHz / sampleRate);
        var lowPassAlpha = 1.0 - Math.Exp(-2.0 * Math.PI * settings.BandLimitHighHz / sampleRate);
        double hpPreviousInput = 0, hpPreviousOutput = 0, lpPreviousOutput = 0;
        var random = new Random(noiseSeed);

        for (var i = 0; i < output.Length; i++)
        {
            var sample = output[i] / 32768.0;
            var highPassed = highPassAlpha * (hpPreviousOutput + sample - hpPreviousInput);
            hpPreviousInput = sample;
            hpPreviousOutput = highPassed;
            var bandPassed = lpPreviousOutput + lowPassAlpha * (highPassed - lpPreviousOutput);
            lpPreviousOutput = bandPassed;
            var noise = (random.NextDouble() * 2.0 - 1.0) * settings.NoiseMix;
            var value = Math.Clamp((bandPassed + noise) * settings.OutputGain, -1.0, 1.0);
            output[i] = (short)Math.Round(value * 32767.0);
        }
        return output;
    }
}
