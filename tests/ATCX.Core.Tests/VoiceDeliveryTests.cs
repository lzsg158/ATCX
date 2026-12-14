using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class VoiceDeliveryTests
{
    [Fact]
    public void TextIsImmediateAndReceiptIsNotReadbackAuthority()
    {
        using var channel = new VoiceTransport();
        var g = channel.Recover();
        Assert.True(channel.Publish(1, "simulated request", requiresReadback: true)!.TextDelivered);
        Assert.True(channel.MarkPlayed(1, g));
        Assert.False(channel.Find(1)!.Heard);
        Assert.False(channel.MarkPlayed(1, g));
        Assert.True(channel.ConfirmHeard(1));
        Assert.False(channel.ConfirmHeard(1));
        Assert.Single(channel.Pending);
        channel.Retire(1);
        Assert.Empty(channel.Pending);
        Assert.True(channel.Find(1)!.Retired);
    }

    [Fact]
    public void TextDuringOutageAndEmergencySurviveWithoutAutoReplayOrReactivation()
    {
        using var channel = new VoiceTransport();
        var g = channel.Recover();
        channel.Publish(1, "revoked", true);
        channel.Retire(1);
        channel.Publish(2, "interrupted", true);
        Assert.True(channel.Fallback(g, VoiceStage.Synthesis, VoiceFault.Service));
        channel.Publish(3, "警报", emergency: true);
        var restored = channel.Recover();
        Assert.True(restored > g);
        Assert.False(channel.Fallback(g, VoiceStage.Recognition, VoiceFault.Service));
        Assert.True(channel.VoiceEnabled);
        Assert.Equal(new long[] { 2, 3 }, channel.Pending.Select(m => m.Id));
        Assert.All(channel.Pending, m => Assert.False(m.Played));
        Assert.False(channel.MarkPlayed(2, g));
        Assert.False(channel.MarkPlayed(2, restored));
        Assert.False(channel.MarkPlayed(3, restored));
        Assert.True(channel.ConfirmHeard(3));
        Assert.Equal(2, Assert.Single(channel.Pending).Id);
        Assert.Null(channel.Publish(1, "revoked", true));
        Assert.Null(channel.Publish(3, "警报", emergency: true));
    }

    [Fact]
    public void BackpressureNeverEvictsPendingAndReplayFloorSurvivesHistoryEviction()
    {
        using var channel = new VoiceTransport(capacity: 2);
        channel.Publish(1, "pending", true);
        channel.Publish(2, "noncritical");
        channel.Publish(3, "priority", emergency: true);
        Assert.Null(channel.Find(2));
        Assert.Null(channel.Publish(2, "retry"));
        Assert.Throws<InvalidOperationException>(() => channel.Publish(4, "overflow"));
        Assert.Equal(new long[] { 1, 3 }, channel.Pending.Select(m => m.Id));
        channel.Retire(1);
        Assert.NotNull(channel.Publish(4, "after reconciliation"));
        Assert.Null(channel.Publish(1, "revive", true));
        Assert.Equal(3, Assert.Single(channel.Pending).Id);
    }

    [Fact]
    public void NoCrossFlightSessionCollisionAndNoLateOrUnkeyedFinal()
    {
        using var channel = new VoiceTransport();
        using var other = new VoiceTransport();
        var first = channel.Recover();
        Assert.NotEqual(channel.SessionId(first), other.SessionId(other.Recover()));
        Assert.False(channel.AcceptFinal(first, 0, false, true));
        Assert.False(channel.AcceptFinal(first, 1, true, false));
        Assert.False(channel.AcceptFinal(first, 1, true, true));
        Assert.True(channel.AcceptFinal(first, 2, true, true));
        Assert.False(channel.AcceptFinal(first, 2, true, true));
        channel.Fallback(first, VoiceStage.Recognition, VoiceFault.Disconnected);
        Assert.False(channel.AcceptFinal(first, 3, true, true));
        var next = channel.Recover();
        Assert.NotEqual(channel.SessionId(first), channel.SessionId(next));
        Assert.False(channel.AcceptFinal(first, 4, true, true));
        Assert.True(channel.AcceptFinal(next, 0, true, true));
    }

    [Fact]
    public async Task ConcurrentDuplicateDeliveryRegistersExactlyOnce()
    {
        using var channel = new VoiceTransport();
        var results = await Task.WhenAll(Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() => channel.Publish(1, "one", true, true))));
        Assert.Single(results, r => r is not null);
        Assert.Single(channel.Pending);
        Assert.True(channel.ConfirmHeard(1));
        Assert.Single(channel.Pending);
        channel.Retire(1);
        Assert.Empty(channel.Pending);
    }
}
