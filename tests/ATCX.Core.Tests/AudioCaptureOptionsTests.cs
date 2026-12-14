using ATCX.Speech.Audio;
using ATCX.Speech.Doubao;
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

    [Fact]
    public void RealtimeAsrOptionsDefaultToHighAccuracyAndValidServerVad()
    {
        var options = new DoubaoAsrOptions();
        options.Validate();
        Assert.Equal("high", options.Delay);
        Assert.Equal(800, options.SilenceDurationMilliseconds);
        Assert.Equal("ATCX_SPEECH_DOUBAO_ASR_API_KEY", DoubaoAsrOptions.ApiKeyEnvironmentVariable);
    }

    [Theory]
    [InlineData("fast")]
    [InlineData("")]
    public void RejectsUnsupportedRecognitionDelay(string delay)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DoubaoAsrOptions(delay).Validate());
    }

    [Theory]
    [InlineData(99)]
    [InlineData(5001)]
    public void RejectsUnsupportedVadSilenceThreshold(int milliseconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DoubaoAsrOptions(SilenceDurationMilliseconds: milliseconds).Validate());
    }
}
