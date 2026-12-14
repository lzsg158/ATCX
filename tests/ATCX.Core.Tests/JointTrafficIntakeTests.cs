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
    public void QuarantineClearsBothAssociationAndBindingWithoutMutatingOriginal()
    {
        var clock = new Clock();
        var picture = new TrafficPicture(out var registry, clock);
        var provider = registry.Register("ground-training", AccTrafficSource.MultiplayerAircraft,
            TrafficAccess.Positions | TrafficAccess.NativeLink);
        var client = picture.OpenSimConnectSession();
        var native = new TrafficSample(SimConnectAccTrackAdapter.FromNearbyAircraft(4,
            "A100", 0, 0, 12000, 220, 80, clock.Now, 0));
        client.ReplaceNearby(clock.Now, [native]);
        var claim = native with { LinkedSimObjectId = 4, Binding = client.Capture(provider, "SIM-4") };
        Assert.NotNull(claim.Binding);
        var isolated = Assert.Single(JointTrafficIntake.IsolateExternalRows([claim]));
        Assert.Null(isolated.Binding);
        Assert.Null(isolated.LinkedSimObjectId);
        Assert.NotNull(claim.Binding);
        Assert.Equal((uint?)4, claim.LinkedSimObjectId);
    }

    [Fact]
    public void StaleExternalClaimNeverLabelsAReusedNativeIdButRemainsASeparateTrack()
    {
        var clock = new Clock();
        var p = new TrafficPicture(out var jointRegistry, clock);
        var jointPositions = jointRegistry.Register("isolated", AccTrafficSource.MultiplayerAircraft, TrafficAccess.Positions);
        TrafficSample Native(string call) => new(SimConnectAccTrackAdapter.FromNearbyAircraft(4, call, 0, 0,
            12000, 220, 80, clock.Now, 0), "TRAINER");
        var first = Native("A100");
        p.ReplaceNearby(clock.Now, [first]);
        var link = first with { LinkedSimObjectId = 4, Track = first.Track with { Source = AccTrafficSource.MultiplayerAircraft } };
        Assert.True(p.TryReplaceProvider(jointPositions, clock.Now, JointTrafficIntake.IsolateExternalRows([link])));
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
