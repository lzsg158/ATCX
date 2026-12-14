using ATCX.Core.Acc;
using ATCX.Core.Traffic;
using Xunit;

namespace ATCX.Core.Tests;

// Synthetic training observations and sectors only. No multiplayer service or simulator connection.
public class TrafficProTests
{
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(double seconds = 1) => now = now.AddSeconds(seconds);
    }

    private readonly Clock clock = new();
    private DateTimeOffset Now => clock.GetUtcNow();
    private TrafficSample Object(uint id, double lon = 1, string label = "CCA1234") =>
        new(SimConnectAccTrackAdapter.FromNearbyAircraft(id, label, 1, lon, 18000, 300, 90, Now, 1000), "A320");
    private TrafficEvidence Proof(uint id, AccTrafficSource source, string provider = "training") =>
        new($"SIM-{id}", "CCA1234", source, provider, Now);
    private static AccRadarAutomationMonitor Monitor() =>
        new(new AccSectorDirectory([new AccSector("TRAIN", "Training", "SIM", "TRAIN-ONLY",
            AccAltitudeBand.High, 10000, 30000, [new(0,0), new(0,2), new(2,2), new(2,0)])]));

    [Fact]
    public void OwnTwoAiAndTwoOnlineWithIdenticalLabelsAndCoordinatesStayDistinct()
    {
        var p = new TrafficPicture(clock);
        p.PublishOwn(SimConnectAccTrackAdapter.FromOwnAircraft(1, 1, 18000, 240, 89, Now, "CCA1234"), "A320");
        p.ReplaceNearby(Now, [Object(1), Object(2), Object(3), Object(4), Object(4)]);
        p.ReplaceEvidence([Proof(1, AccTrafficSource.AiAircraft), Proof(2, AccTrafficSource.AiAircraft),
            Proof(3, AccTrafficSource.MultiplayerAircraft), Proof(4, AccTrafficSource.MultiplayerAircraft)]);
        ITrafficPicture acc = p, approach = p, tower = p;
        var snapshot = acc.Read();
        Assert.Equal(5, snapshot.RadarTracks.Select(t => t.TrackId).Distinct().Count());
        Assert.Equal(2, approach.Read().Targets.Count(x => x.Track.Source == AccTrafficSource.MultiplayerAircraft));
        Assert.Equal(2, tower.Read().Targets.Count(x => x.Track.Source == AccTrafficSource.AiAircraft));
        Assert.Single(snapshot.Targets, t => t.Confidence == OriginConfidence.Own);
        Assert.All(snapshot.Targets, t => Assert.Equal("A320", t.AircraftModel));
    }

    [Fact]
    public void NewestPositionWinsWithoutMutatingPreviousReadOrRewindingOnLateFrames()
    {
        var p = new TrafficPicture(clock);
        var old = Object(1);
        p.ReplaceNearby(Now, [old]);
        var first = p.Read();
        clock.Advance();
        var next = Object(1, 1.02, "UPDATED");
        p.ReplaceNearby(Now, [next, old]);
        p.ReplaceNearby(old.Track.UpdatedAtUtc, []);
        clock.Advance();
        p.ReplaceNearby(Now, [old]);
        var row = Assert.Single(p.Read().RadarTracks);
        Assert.Equal(next.Track, row);
        Assert.Equal(old.Track, Assert.Single(first.RadarTracks));
        Assert.Equal(1000, row.VerticalSpeedFpm);
        Assert.Equal(300d, row.GroundSpeedKnots);
        Assert.Equal(90, row.TrackDegrees);
    }

    [Fact]
    public void WithdrawalIsImmediateAndOldRowsCannotResurrectAnObject()
    {
        var p = new TrafficPicture(clock);
        var old = Object(2);
        p.ReplaceNearby(Now, [Object(1), old]);
        p.ReplaceEvidence([Proof(2, AccTrafficSource.AiAircraft)]);
        clock.Advance();
        p.ReplaceNearby(Now, [Object(1)]);
        Assert.Equal(TrafficLoss.Withdrawn, Assert.Single(p.Read().Inactive).Reason);
        clock.Advance();
        p.ReplaceNearby(Now, [Object(1), old]);
        Assert.Equal("SIM-1", Assert.Single(p.Read().RadarTracks).TrackId);
        clock.Advance();
        p.ReplaceNearby(Now, [Object(1), Object(2)]);
        var recovered = Assert.Single(p.Read().Targets, t => t.Track.TrackId == "SIM-2");
        Assert.Equal(Now, recovered.RecoveredAtUtc);
        Assert.Equal(AccTrafficSource.UnclassifiedAircraft, recovered.Track.Source);
    }

    [Fact]
    public void CachedRowsDoNotRenewExpiryEvenWithoutDisconnect()
    {
        var p = new TrafficPicture(clock);
        var row = Object(1);
        p.ReplaceNearby(Now, [row]);
        clock.Advance(6);
        p.ReplaceNearby(Now, [row]);
        Assert.Single(p.Read().RadarTracks);
        clock.Advance(.001);
        Assert.Empty(p.Read().RadarTracks);
        Assert.Equal(TrafficLoss.Expired, Assert.Single(p.Read().Inactive).Reason);
        clock.Advance(60);
        Assert.Empty(p.Read().Inactive);
    }

    [Fact]
    public void RecoveryIsDetectedEvenWhenNobodyReadDuringGap()
    {
        var p = new TrafficPicture(clock);
        p.ReplaceNearby(Now, [Object(1)]);
        clock.Advance(7);
        p.ReplaceNearby(Now, [Object(1)]);
        Assert.Equal(Now, Assert.Single(p.Read().Targets).RecoveredAtUtc);
        p.Reset();
        Assert.Empty(p.Read().Targets);
        Assert.Empty(p.Read().Inactive);
    }

    [Fact]
    public void ProviderIdsRequireExplicitBindingAndPrimaryLossKeepsFreshBackup()
    {
        var p = new TrafficPicture(clock);
        var local = Object(7);
        var verified = local with { Track = local.Track with { Source = AccTrafficSource.MultiplayerAircraft } };
        p.ReplaceNearby(Now, [local]);
        p.ReplaceProvider("feed-A", Now, [verified]);
        p.ReplaceProvider("feed-B", Now, [verified]);
        Assert.Equal(3, p.Read().Targets.Count);
        clock.Advance();
        p.ReplaceProvider("feed-A", Now, [verified with { LinkedSimObjectId = 7 }]);
        p.ReplaceProvider("feed-B", Now, []);
        var merged = Assert.Single(p.Read().Targets);
        Assert.Equal("SimConnect", merged.PositionProvider);
        Assert.Equal(OriginConfidence.ProviderReported, merged.Confidence);
        Assert.Equal("feed-A", Assert.Single(merged.OriginProviders));
        clock.Advance();
        p.ReplaceNearby(Now, []);
        Assert.Equal("feed-A", Assert.Single(p.Read().Targets).PositionProvider);
        clock.Advance();
        p.ReplaceProvider("feed-A", Now, []);
        Assert.Empty(p.Read().Targets);
    }

    [Fact]
    public void DisagreementAndEvidenceTimeoutOnlyRemoveClassification()
    {
        var p = new TrafficPicture(clock);
        p.ReplaceNearby(Now, [Object(1)]);
        var ai = Proof(1, AccTrafficSource.AiAircraft);
        p.ReplaceEvidence([ai, ai with { Provider = "other" }]);
        Assert.Equal(OriginConfidence.Corroborated, Assert.Single(p.Read().Targets).Confidence);
        p.ReplaceEvidence([ai, Proof(1, AccTrafficSource.MultiplayerAircraft, "online")]);
        var ambiguous = Assert.Single(p.Read().Targets);
        Assert.Equal(OriginConfidence.Conflicting, ambiguous.Confidence);
        Assert.Equal(AccTrafficSource.UnclassifiedAircraft, ambiguous.Track.Source);
        clock.Advance(4);
        p.ReplaceNearby(Now, [Object(1)]);
        clock.Advance(3);
        Assert.Equal(OriginConfidence.Unverified, Assert.Single(p.Read().Targets).Confidence);
    }

    [Fact]
    public void MalformedFutureAndDelayedRowsCannotSuppressGoodTrafficOrSpoofOwn()
    {
        var p = new TrafficPicture(clock);
        var row = Object(2).Track;
        p.ReplaceNearby(Now, [Object(1), new(row with { GroundSpeedKnots = -1 }),
            new(row with { UpdatedAtUtc = Now.AddSeconds(-7) }), new(row with { UpdatedAtUtc = Now.AddSeconds(1) }),
            new(row with { VerticalSpeedFpm = double.NaN }), new(row with { Position = new(94, 1) }),
            new(row with { TrackId = "MSFS-USER-AIRCRAFT" }), new(row with { Source = AccTrafficSource.OwnAircraft })]);
        p.ReplaceProvider("ext", Now, [new(row, LinkedSimObjectId: 0)]);
        p.ReplaceNearby(Now.AddMinutes(1), []);
        Assert.Equal("SIM-1", Assert.Single(p.Read().RadarTracks).TrackId);
    }

    [Fact]
    public void SharedTracksDriveExistingCpaAndAccHandoffsThenExpireTogether()
    {
        var p = new TrafficPicture(clock);
        var monitor = Monitor();
        var b = Object(2, 1 + 10.0 / 60).Track with { AltitudeFeet = 20000, TrackDegrees = 270, VerticalSpeedFpm = -1000 };
        p.ReplaceNearby(Now, [Object(1), new(b)]);
        var result = monitor.Evaluate(p.Read().RadarTracks);
        var cpa = Assert.Single(result.Conflicts);
        Assert.InRange(cpa.TimeToClosestPointMinutes!.Value, .99, 1.01);
        Assert.NotEqual(cpa.TrackIdA, cpa.TrackIdB);
        Assert.Equal(2, result.HandoffWorkflows!.Count);
        Assert.False(monitor.TrySetHandoffStatus("CCA1234", AccHandoffStatus.Accepted, Now));
        Assert.True(monitor.TrySetHandoffStatus("#SIM-1", AccHandoffStatus.Accepted, Now));
        clock.Advance(7);
        result = monitor.Evaluate(p.Read().RadarTracks);
        Assert.Empty(result.Conflicts);
        Assert.Empty(result.HandoffWorkflows!);
        Assert.False(monitor.TrySetHandoffStatus("#SIM-1", AccHandoffStatus.Completed, Now));
    }

    [Fact]
    public void DelayedAttributionCannotFollowAReusedIdAcrossAWithdrawalOrSessionReset()
    {
        var p = new TrafficPicture(clock);
        var prior = Object(1);
        var ai = Proof(1, AccTrafficSource.AiAircraft);
        p.ReplaceNearby(Now, [prior]);
        clock.Advance();
        p.ReplaceNearby(Now, []);
        clock.Advance();
        p.ReplaceNearby(Now, [Object(1)]);
        p.ReplaceEvidence([ai]);
        Assert.Equal(OriginConfidence.Unverified, Assert.Single(p.Read().Targets).Confidence);
        p.Reset();
        clock.Advance();
        p.ReplaceProvider("late", Now, [prior with { LinkedSimObjectId = 1 }]);
        Assert.Empty(p.Read().Targets);
        p.ReplaceNearby(Now, [Object(1)]);
        p.ReplaceEvidence([ai]);
        Assert.Equal(OriginConfidence.Unverified, Assert.Single(p.Read().Targets).Confidence);
        p.ReplaceEvidence([Proof(1, AccTrafficSource.MultiplayerAircraft)]);
        Assert.Equal(AccTrafficSource.MultiplayerAircraft, Assert.Single(p.Read().RadarTracks).Source);
    }

    [Fact]
    public void ADisconnectedExternalFeedDoesNotRemoveTheSimulatorFixOrLeaveAnOnlineLabel()
    {
        var p = new TrafficPicture(clock);
        var native = Object(7);
        p.ReplaceNearby(Now, [native]);
        clock.Advance();
        var online = Object(7, 1.1).Track with { Source = AccTrafficSource.MultiplayerAircraft };
        p.ReplaceProvider("network", Now, [new(online, LinkedSimObjectId: 7)]);
        Assert.Equal(online, Assert.Single(p.Read().RadarTracks));
        clock.Advance();
        p.ReplaceProvider("network", Now, []);
        Assert.Equal(native.Track, Assert.Single(p.Read().RadarTracks));
        clock.Advance(5);
        Assert.Empty(p.Read().RadarTracks);
    }
}
