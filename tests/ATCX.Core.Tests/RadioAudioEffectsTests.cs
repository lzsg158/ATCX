using Xunit;
using ATCX.Speech.Audio;

namespace ATCX.Core.Tests;

public class RadioAudioEffectsTests
{
    [Fact]
    public void DisabledEffectsPreserveSamples()
    {
        short[] input = [0, 1000, -1000, 32000, -32000];
        var output = RadioAudioEffects.ProcessPcm16(input, 24000,
            new RadioEffectSettings(Enabled: false));
        Assert.Equal(input, output);
    }

    [Fact]
    public void EffectsAreDeterministicForSameSeed()
    {
        short[] input = Enumerable.Range(0, 2048)
            .Select(i => (short)(Math.Sin(i * 0.07) * 12000)).ToArray();
        var settings = new RadioEffectSettings();
        var first = RadioAudioEffects.ProcessPcm16(input, 24000, settings, 42);
        var second = RadioAudioEffects.ProcessPcm16(input, 24000, settings, 42);
        Assert.Equal(first, second);
        Assert.Equal(input.Length, first.Length);
    }

    [Fact]
    public void InvalidSampleRateIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RadioAudioEffects.ProcessPcm16([1, 2], 1000, new RadioEffectSettings()));
    }
}
