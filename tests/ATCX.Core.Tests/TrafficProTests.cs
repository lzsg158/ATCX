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

    private AccRadarTrack OwnTrack(double altitude = 18000) =>
        SimConnectAccTrackAdapter.FromOwnAircraft(1, 1, altitude, 240, 90, Now, "CCA1234");

    [Fact]
    public void SimConnectDisconnectRetainsExternalPositionsAndIndependentEvidenceUntilTheirOriginalExpiry()
    {
        var picture = new TrafficPicture(clock);
        var client = picture.OpenSimConnectSession();
        var backup = Object(7, 1.2) with { LinkedSimObjectId = 7 };
        picture.ReplaceProvider("network", Now, [backup, Object(8, 1.3)]);
        picture.ReplaceEvidence([Proof(7, AccTrafficSource.MultiplayerAircraft, "directory")]);
        clock.Advance();
        client.PublishOwn(OwnTrack());
        client.ReplaceNearby(Now, [Object(1), Object(7)]);
        var before = picture.Read();
        Assert.Equal(4, before.Targets.Count);
        Assert.Equal("SimConnect", Assert.Single(before.Targets, x => x.Track.TrackId == "SIM-7").PositionProvider);

        client.Disconnect();
        var after = picture.Read();
        Assert.Equal(2, after.Targets.Count);
        Assert.All(after.Targets, x => Assert.Equal("network", x.PositionProvider));
        Assert.Contains(after.Targets, x => x.Track.Position.Longitude == 1.3);
        var fallback = Assert.Single(after.Targets, x => x.Track.TrackId == "SIM-7");
        Assert.Equal(backup.Track.Position, fallback.Track.Position);
        Assert.Equal(backup.Track.UpdatedAtUtc, fallback.Track.UpdatedAtUtc);
        Assert.Equal(AccTrafficSource.MultiplayerAircraft, fallback.Track.Source);
        Assert.Equal("directory", Assert.Single(fallback.OriginProviders));
        Assert.Equal(2, after.Inactive.Count);
        Assert.Contains(after.Inactive, x => x.TrackId == "SIM-1");
        Assert.Contains(after.Inactive, x => x.TrackId == "MSFS-USER-AIRCRAFT");
        clock.Advance(5.1);
        Assert.Empty(picture.Read().RadarTracks);
    }

    [Fact]
    public void SimConnectReconnectAcceptsNewOwnAndNearbyFramesWhileExternalFeedKeepsUpdating()
    {
        var picture = new TrafficPicture(clock);
        var first = picture.OpenSimConnectSession();
        first.PublishOwn(OwnTrack());
        first.ReplaceNearby(Now, [Object(1)]);
        picture.ReplaceProvider("external", Now, [Object(2)]);
        clock.Advance();
        first.Disconnect();
        picture.ReplaceProvider("external", Now, [Object(2, 1.4)]);
        Assert.Equal(1.4, Assert.Single(picture.Read().RadarTracks).Position.Longitude);

        clock.Advance();
        var next = picture.OpenSimConnectSession();
        next.PublishOwn(OwnTrack(19000));
        next.ReplaceNearby(Now, [Object(1, 1.5)]);
        clock.Advance();
        next.PublishOwn(OwnTrack(19500));
        next.ReplaceNearby(Now, [Object(1, 1.6)]);
        var targets = picture.Read().Targets;
        Assert.Equal(3, targets.Count);
        Assert.Equal(19500, Assert.Single(targets, x => x.Track.Source == AccTrafficSource.OwnAircraft).Track.AltitudeFeet);
        Assert.Equal(1.6, Assert.Single(targets, x => x.Track.TrackId == "SIM-1").Track.Position.Longitude);
        Assert.Equal(1.4, Assert.Single(targets, x => x.PositionProvider == "external").Track.Position.Longitude);
    }

    [Fact]
    public void OldSessionCannotPublishOrDisconnectItsSuccessorEvenWithFreshTimestamps()
    {
        var picture = new TrafficPicture(clock);
        var old = picture.OpenSimConnectSession();
        var delayed = Object(7);
        old.ReplaceNearby(Now, [Object(1)]);
        clock.Advance();
        old.Disconnect();
        clock.Advance();
        old.PublishOwn(OwnTrack());
        old.ReplaceNearby(Now, [Object(1)]);
        Assert.Empty(picture.Read().RadarTracks);

        var live = picture.OpenSimConnectSession();
        var own = OwnTrack(21000);
        var good = Object(2);
        live.PublishOwn(own);
        live.ReplaceNearby(Now, [good]);
        clock.Advance();
        old.PublishOwn(OwnTrack());
        old.ReplaceNearby(Now, [Object(1)]);
        old.Disconnect();
        live.ReplaceNearby(Now, [delayed]);
        var snapshot = picture.Read();
        Assert.Equal(2, snapshot.RadarTracks.Count);
        Assert.Contains(own, snapshot.RadarTracks);
        Assert.Contains(good.Track, snapshot.RadarTracks);
        clock.Advance();
        live.ReplaceNearby(Now, [delayed, Object(3)]);
        Assert.Equal("SIM-3", Assert.Single(picture.Read().Targets, x => x.PositionProvider == "SimConnect").Track.TrackId);
    }

    [Fact]
    public void ExplicitResetClearsAllSourcesHistoryEvidenceAndOutstandingSimConnectHandles()
    {
        var picture = new TrafficPicture(clock);
        var client = picture.OpenSimConnectSession();
        client.PublishOwn(OwnTrack());
        client.ReplaceNearby(Now, [Object(1), Object(2)]);
        picture.ReplaceProvider("external", Now, [Object(3)]);
        picture.ReplaceEvidence([Proof(1, AccTrafficSource.AiAircraft)]);
        clock.Advance();
        client.ReplaceNearby(Now, [Object(1)]);
        var before = picture.Read();
        Assert.Equal(3, before.Targets.Count);
        Assert.Single(before.Inactive);
        Assert.Contains(before.RadarTracks, x => x.Source == AccTrafficSource.AiAircraft);

        picture.Reset();
        clock.Advance();
        client.PublishOwn(OwnTrack());
        client.ReplaceNearby(Now, [Object(2)]);
        var cleared = picture.Read();
        Assert.Empty(cleared.Targets);
        Assert.Empty(cleared.Inactive);
        var next = picture.OpenSimConnectSession();
        next.ReplaceNearby(Now, [Object(1)]);
        var target = Assert.Single(picture.Read().Targets);
        Assert.Equal(OriginConfidence.Unverified, target.Confidence);
        Assert.Empty(target.OriginProviders);
        Assert.Null(target.RecoveredAtUtc);
    }

    [Fact]
    public void SimStateIsSweepLocalAndIndependentOfProviderProofs()
    {
        var p = new TrafficPicture(clock);
        p.ReplaceNearby(Now, [Object(4) with { AiTrafficState = "enroute" }]);
        Assert.Equal(AccTrafficSource.AiAircraft, Assert.Single(p.Read().RadarTracks).Source);
        p.ReplaceEvidence([Proof(4, AccTrafficSource.MultiplayerAircraft)]);
        Assert.Equal(OriginConfidence.Conflicting, Assert.Single(p.Read().Targets).Confidence);
        clock.Advance();
        p.ReplaceNearby(Now, [Object(4) with { AircraftModel = "B738" }]);
        Assert.Equal(OriginConfidence.Unverified, Assert.Single(p.Read().Targets).Confidence);
    }

    [Fact]
    public void ObjectReuseWithoutEmptySweepRejectsOldIdentityEvenAfterLabelReturns()
    {
        var p = new TrafficPicture(clock);
        var proof = Proof(4, AccTrafficSource.MultiplayerAircraft);
        p.ReplaceNearby(Now, [Object(4)]);
        p.ReplaceEvidence([proof]);
        clock.Advance();
        p.ReplaceNearby(Now, [Object(4, label: "NEW")]);
        clock.Advance();
        p.ReplaceNearby(Now, [Object(4)]);
        p.ReplaceEvidence([proof]);
        Assert.Equal(OriginConfidence.Unverified, Assert.Single(p.Read().Targets).Confidence);
    }

    [Fact]
    public void FreshBackupCannotClassifyAReusedNativeIdAfterReconnect()
    {
        var p = new TrafficPicture(clock);
        var client = p.OpenSimConnectSession();
        client.ReplaceNearby(Now, [Object(7)]);
        var proof = Proof(7, AccTrafficSource.MultiplayerAircraft);
        var linked = new TrafficSample(Object(7).Track with
            { TrackId = "peer7", Source = AccTrafficSource.MultiplayerAircraft }, "A320", 7);
        p.ReplaceProvider("remote", Now, [linked]);
        p.ReplaceEvidence([proof]);
        client.Disconnect();
        Assert.Equal("remote", Assert.Single(p.Read().Targets).PositionProvider);
        clock.Advance();
        var next = p.OpenSimConnectSession();
        clock.Advance();
        next.ReplaceNearby(Now, [Object(7)]);
        p.ReplaceProvider("remote", Now, [linked]);
        p.ReplaceEvidence([proof]);
        var frame = p.Read();
        Assert.Equal(2, frame.Targets.Count);
        Assert.Equal(OriginConfidence.Unverified, Assert.Single(frame.Targets, t => t.Track.TrackId == "SIM-7").Confidence);
        var backup = Assert.Single(frame.Targets, t => t.PositionProvider == "remote");
        Assert.EndsWith("/peer7", backup.Track.TrackId);
        Assert.Equal(linked.Track.UpdatedAtUtc, backup.Track.UpdatedAtUtc);
        clock.Advance();
        p.ReplaceProvider("remote", Now, [linked with { Track = linked.Track with { UpdatedAtUtc = Now } }]);
        Assert.Equal(AccTrafficSource.MultiplayerAircraft, Assert.Single(p.Read().RadarTracks).Source);
    }

    [Fact]
    public void ChangingModelDoesNotTransferAnOldProviderLinkToANewObject()
    {
        var p = new TrafficPicture(clock);
        p.ReplaceNearby(Now, [Object(9)]);
        p.ReplaceProvider("remote", Now, [new(Object(9).Track with
            { Source = AccTrafficSource.MultiplayerAircraft }, "A320", 9)]);
        clock.Advance();
        p.ReplaceNearby(Now, [Object(9) with { AircraftModel = "B738" }]);
        var frame = p.Read();
        Assert.Equal(2, frame.Targets.Count);
        Assert.Equal(OriginConfidence.Unverified, Assert.Single(frame.Targets, t => t.AircraftModel == "B738").Confidence);
        Assert.Equal(AccTrafficSource.MultiplayerAircraft, Assert.Single(frame.Targets, t => t.AircraftModel == "A320").Track.Source);
    }
}
