using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Traffic;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class JointTrafficIntakeTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(50);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void StaleExternalClaimNeverLabelsAReusedNativeIdButRemainsASeparateTrack()
    {
        var clock = new Clock();
        var p = new TrafficPicture(clock);
        TrafficSample Native(string call) => new(SimConnectAccTrackAdapter.FromNearbyAircraft(4, call, 0, 0,
            12000, 220, 80, clock.Now, 0), "TRAINER");
        var first = Native("A100");
        p.ReplaceNearby(clock.Now, [first]);
        var link = first with { LinkedSimObjectId = 4, Track = first.Track with { Source = AccTrafficSource.MultiplayerAircraft } };
        p.ReplaceProvider("isolated", clock.Now, JointTrafficIntake.IsolateExternalRows([link]));
        clock.Now = clock.Now.AddSeconds(1);
        p.ReplaceNearby(clock.Now, [Native("B100")]);
        clock.Now = clock.Now.AddSeconds(1);
        p.ReplaceNearby(clock.Now, [Native("A100")]);
        var rows = p.Read().Targets;
        var native = Assert.Single(rows, row => row.Track.TrackId == "SIM-4");
        Assert.Equal(OriginConfidence.Unverified, native.Confidence);
        Assert.Equal(AccTrafficSource.UnclassifiedAircraft, native.Track.Source);
        var external = Assert.Single(rows, row => row.Track.TrackId.StartsWith("EXT/", StringComparison.Ordinal));
        Assert.Equal(AccTrafficSource.MultiplayerAircraft, external.Track.Source);
        Assert.Equal((uint?)4, link.LinkedSimObjectId); // Never mutate provider input.
    }
}
