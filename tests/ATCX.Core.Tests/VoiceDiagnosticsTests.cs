using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class VoiceDiagnosticsTests
{
    [Fact]
    public void ParallelProducersHaveABoundedConsecutiveTailAndImmutableSnapshot()
    {
        var log = new VoiceDiagnostics(64);
        Parallel.For(0, 2000, i => log.Record(1, VoiceStage.Capture, TimeSpan.FromTicks(i)));
        var snapshot = log.Snapshot();
        log.Record(2, VoiceStage.Session, TimeSpan.Zero);
        Assert.Equal(1936, snapshot.Dropped);
        Assert.Equal(Enumerable.Range(1937, 64).Select(i => (long)i), snapshot.Events.Select(e => e.Sequence));
        Assert.Equal(2001, log.Snapshot().Events.Last().Sequence);
    }

    [Fact]
    public void OnlySuccessfulDurationsEnterRollingPercentiles()
    {
        var log = new VoiceDiagnostics();
        for (var i = 1; i <= 100; ++i)
            log.Record(0, VoiceStage.Playback, TimeSpan.FromMilliseconds(i));
        log.Record(0, VoiceStage.Playback, TimeSpan.FromSeconds(20), VoiceFault.Timeout);
        log.Record(0, VoiceStage.Playback, TimeSpan.Zero, VoiceFault.Cancelled);
        var s = log.Snapshot().Stages.Single(x => x.Stage == VoiceStage.Playback);
        Assert.Equal((100, 1, 1, 1), (s.Successes, s.Failures, s.Timeouts, s.Cancellations));
        Assert.Equal(50.5, s.MeanMs);
        Assert.Equal(50, s.P50Ms);
        Assert.Equal(95, s.P95Ms);
        Assert.Equal(99, s.P99Ms);
        Assert.Equal(VoiceHealth.Degraded, log.Snapshot().Health);
    }

    [Fact]
    public void DeviceFaultSurvivesEvictionAndCancellationUntilSameStageRecovers()
    {
        var log = new VoiceDiagnostics(1);
        Assert.Equal(VoiceHealth.Unknown, log.Snapshot().Health);
        log.Record(1, VoiceStage.Capture, TimeSpan.Zero, VoiceFault.Device);
        foreach (var stage in new[] { VoiceStage.Recognition, VoiceStage.Synthesis, VoiceStage.Playback })
            log.Record(1, stage, TimeSpan.Zero);
        log.Record(1, VoiceStage.Capture, TimeSpan.Zero, VoiceFault.Cancelled);
        Assert.Equal(VoiceHealth.Unavailable, log.Snapshot().Health);
        log.Record(1, VoiceStage.Capture, TimeSpan.Zero);
        Assert.Equal(VoiceHealth.Healthy, log.Snapshot().Health);
    }

    [Fact]
    public void OlderCallbacksCannotPolluteNewHealthOrLatency()
    {
        var log = new VoiceDiagnostics();
        log.Record(1, VoiceStage.Recognition, TimeSpan.FromMinutes(1));
        log.Record(2, VoiceStage.Session, TimeSpan.Zero);
        log.Record(1, VoiceStage.Recognition, TimeSpan.Zero, VoiceFault.Disconnected);
        var s = log.Snapshot();
        Assert.Equal(2, s.Generation);
        Assert.Equal(1, s.Stale);
        Assert.Equal(VoiceHealth.Unknown, s.Health);
        Assert.Null(s.Stages.Single(x => x.Stage == VoiceStage.Recognition).P95Ms);
        Assert.Equal(2, s.Events.Count);
    }

    [Fact]
    public void NoProviderMessageOrPayloadInDiagnostics()
    {
        var log = new VoiceDiagnostics();
        const string sensitive = "X-Api-Key: sentinel; transcript; base64-PCM";
        Exception[] errors = [new HttpRequestException(sensitive, null, HttpStatusCode.Forbidden),
            new WebSocketException(sensitive), new InvalidDataException(sensitive), new IOException(sensitive),
            new TimeoutException(sensitive), new OperationCanceledException(sensitive),
            new InvalidOperationException(sensitive), new Exception(sensitive)];
        foreach (var error in errors)
            log.Record(1, VoiceStage.Session, TimeSpan.Zero, VoiceDiagnostics.Classify(error));
        Assert.Equal(new[] { VoiceFault.Authentication, VoiceFault.Disconnected, VoiceFault.InvalidData,
            VoiceFault.Device, VoiceFault.Timeout, VoiceFault.Cancelled, VoiceFault.Service, VoiceFault.Unknown },
            log.Snapshot().Events.Select(e => e.Fault));
        Assert.DoesNotContain("sentinel", JsonSerializer.Serialize(log.Snapshot()));
    }

    [Fact]
    public void RejectInvalidBoundsAndUnboundedStageCardinality()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VoiceDiagnostics(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VoiceDiagnostics(4097));
        var log = new VoiceDiagnostics();
        Assert.Throws<ArgumentOutOfRangeException>(() => log.Record(-1, VoiceStage.Session, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => log.Record(1, (VoiceStage)45, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => log.Record(1, VoiceStage.Session, TimeSpan.Zero, (VoiceFault)45));
        Assert.Throws<ArgumentOutOfRangeException>(() => log.Record(1, VoiceStage.Session, TimeSpan.MinValue));
        Assert.Empty(log.Snapshot().Events);
    }
}
