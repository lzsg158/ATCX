using ATCX.Speech.Audio;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class AudioCaptureOptionsTests
{
    [Fact]
    public void DefaultOptionsMatchRealtimeAsrMonoPcmRequirements()
    {
        var options = new AudioCaptureOptions();
        options.Validate();
        Assert.Equal(16000, options.SampleRate);
        Assert.Equal(1, options.Channels);
        Assert.Equal(16, options.BitsPerSample);
    }

    [Theory]
    [InlineData(7999, 1, 16, 100)]
    [InlineData(48001, 1, 16, 100)]
    [InlineData(16000, 3, 16, 100)]
    [InlineData(16000, 1, 8, 100)]
    [InlineData(16000, 1, 16, 19)]
    [InlineData(16000, 1, 16, 501)]
    public void RejectsUnsupportedCaptureSettings(int sampleRate, int channels, int bits, int bufferMilliseconds)
    {
        var options = new AudioCaptureOptions(sampleRate, channels, bits, bufferMilliseconds);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Validate());
    }

    [Fact]
    public void RejectsNegativeDeviceNumber()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new AudioCaptureOptions(DeviceNumber: -1).Validate());
    }
}
