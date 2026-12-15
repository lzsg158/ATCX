using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Traffic;
using Xunit;

namespace ATCX.Core.Tests;

// Local joint path only: registered providers and native callbacks, no network or simulator.
public sealed class JointTrafficRebindTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = DateTimeOffset.UnixEpoch.AddDays(1);
        public override DateTimeOffset GetUtcNow() => Now;
        public void Tick() => Now = Now.AddSeconds(1);
    }

    [Theory]
    [InlineData("disconnect")]
    [InlineData("withdrawal")]
    [InlineData("callsign")]
    [InlineData("model")]
    [InlineData("model-loss")]
    public void QuarantinedPeerAndAttestedLinkStaySeparateAcrossNativeIdentityReuse(string change)
    {
        const AccTrafficSource online = AccTrafficSource.MultiplayerAircraft;
        var clock = new Clock();
        var picture = new TrafficPicture(out var registry,clock);
        var peer = registry.Register("peer",online,TrafficAccess.Positions);
        var linker = registry.Register("linker",online,TrafficAccess.Positions | TrafficAccess.NativeLink);
        var verifier = registry.Register("verifier",online,TrafficAccess.Evidence);
        var first = picture.OpenSimConnectSession();
        TrafficSample Native(string call = "CCA1234", string? model = "A320") =>
            new(SimConnectAccTrackAdapter.FromNearbyAircraft(4,call,0,0,12000,220,80,clock.Now,0),model);
        TrafficTarget NativeTarget() => Assert.Single(picture.Read().Targets, t => t.Track.TrackId == "SIM-4");

        first.ReplaceNearby(clock.Now,[Native()]);
        var original = first.Capture(linker,"SIM-4");
        var observation = first.Capture(verifier,"SIM-4");
        var claim = new TrafficEvidence("SIM-4","CCA1234",online,verifier.Name,clock.Now);
        var linked = Native() with
        {
            Track = Native().Track with { Source = online }, LinkedSimObjectId = 4, Binding = original
        };
        Assert.False(picture.ReplaceProvider(peer.Name,clock.Now,[linked]));
        Assert.False(picture.TryReplaceProvider(peer,clock.Now,[linked]));
        Assert.True(picture.TryReplaceProvider(peer,clock.Now,JointTrafficIntake.IsolateExternalRows([linked])));
        Assert.Equal(OriginConfidence.Unverified,NativeTarget().Confidence);
        Assert.True(picture.TryReplaceProvider(linker,clock.Now,[linked]));
        Assert.True(picture.TryPublishEvidence(verifier,observation,claim));
        Assert.Equal(OriginConfidence.Corroborated,NativeTarget().Confidence);

        var current = first;
        clock.Tick();
        switch (change)
        {
            case "disconnect":
                first.Disconnect();
                current = picture.OpenSimConnectSession();
                break;
            case "withdrawal": first.ReplaceNearby(clock.Now,[]); break;
            case "callsign": first.ReplaceNearby(clock.Now,[Native("OTHER")]); break;
            case "model": first.ReplaceNearby(clock.Now,[Native(model:"B738")]); break;
            case "model-loss": first.ReplaceNearby(clock.Now,[Native(model:null)]); break;
        }
        clock.Tick();
        current.ReplaceNearby(clock.Now,[Native()]);
        clock.Tick(); // allow one more consistent fix after a detected callsign jump
        current.ReplaceNearby(clock.Now,[Native()]);
        if (change == "disconnect")
        {
            first.ReplaceNearby(clock.Now,[Native("LATE")]);
            Assert.Null(first.Capture(linker,"SIM-4"));
        }
        var restamped = linked with { Track = linked.Track with { UpdatedAtUtc = clock.Now } };
        Assert.False(picture.TryReplaceProvider(linker,clock.Now,[restamped]));
        Assert.False(picture.TryPublishEvidence(verifier,observation,claim with { ObservedAt = clock.Now }));
        // A fresh claim with matching provider name, id, callsign and timestamp is
        // still anonymous (legacy API) or belongs to a different registration domain.
        var forged = claim with { ObservedAt = clock.Now };
        var foreign = new TrafficPicture(out var otherRegistry,clock);
        var impostor = otherRegistry.Register(verifier.Name,online,TrafficAccess.Evidence);
        var other = foreign.OpenSimConnectSession();
        other.ReplaceNearby(clock.Now,[Native()]);
        var foreignObservation = other.Capture(impostor,"SIM-4");
        Assert.NotNull(foreignObservation);
        Assert.False(picture.ReplaceEvidence([forged]));
        Assert.False(picture.TryPublishEvidence(impostor,foreignObservation,forged));
        Assert.False(picture.TryPublishEvidence(verifier,foreignObservation,forged));
        Assert.False(picture.TryPublishEvidence(impostor,current.Capture(verifier,"SIM-4"),forged));
        var reused = NativeTarget();
        Assert.Equal("CCA1234",reused.Track.Callsign);
        Assert.Equal(OriginConfidence.Unverified,reused.Confidence);
        Assert.Empty(reused.OriginProviders);
        Assert.False(SeatTraffic.Eligible(reused,clock.Now));
        var isolated = picture.Read().Targets.Where(t => t.Track.TrackId.StartsWith("EXT/",StringComparison.Ordinal)).ToArray();
        Assert.Equal(2,isolated.Length);
        Assert.All(isolated,t => Assert.Equal(claim.ObservedAt,t.Track.UpdatedAtUtc));

        // Only new per-provider handles can rebind. The peer never contributes a native proof.
        var fresh = current.Capture(linker,"SIM-4");
        Assert.NotNull(fresh);
        Assert.NotSame(original,fresh);
        Assert.True(picture.TryReplaceProvider(linker,clock.Now,[restamped with { Binding = fresh }]));
        Assert.True(picture.TryPublishEvidence(verifier,current.Capture(verifier,"SIM-4"),
            claim with { ObservedAt = clock.Now }));
        Assert.Equal(new[]{"linker","verifier"},NativeTarget().OriginProviders);
        Assert.Equal(2,picture.Read().Targets.Count);
        Assert.True(registry.Revoke(linker));
        Assert.True(registry.Revoke(verifier));
        Assert.Equal(OriginConfidence.Unverified,NativeTarget().Confidence);
        Assert.Single(picture.Read().Targets,t => t.PositionProvider == peer.Name);
    }
}
