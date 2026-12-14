using ATCX.Core.Acc;
using ATCX.Core.Domain;
using ATCX.Core.Traffic;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class TrafficProAuthenticationTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
        public void Advance(int seconds = 1) => Now = Now.AddSeconds(seconds);
    }

    private const AccTrafficSource Online = AccTrafficSource.MultiplayerAircraft;
    private const AccTrafficSource Ai = AccTrafficSource.AiAircraft;
    private readonly Clock clock = new();
    private readonly TrafficPicture picture;
    private readonly TrafficRegistry registry;
    private readonly TrafficPicture.SimConnectSession client;
    private readonly TrafficProvider trusted;
    private readonly TrafficObservation observed;
    private readonly TrafficEvidence claim;

    public TrafficProAuthenticationTests()
    {
        picture = new(out registry, clock);
        client = picture.OpenSimConnectSession();
        trusted = registry.Register("directory", Online, TrafficAccess.Evidence);
        client.PublishOwn(SimConnectAccTrackAdapter.FromOwnAircraft(0, 0, 12000, 250, 90, clock.Now, "CCA1234", 0)
            with { GroundSpeedKnots = 250 });
        client.ReplaceNearby(clock.Now, [Row()]);
        observed = Assert.IsType<TrafficObservation>(client.Capture(trusted, "SIM-7"));
        claim = new(observed.TrackId, observed.Callsign, Online, trusted.Name, observed.ObservedAt);
    }

    private TrafficSample Row(string callsign = "TEST7", string? model = "A320") =>
        new(SimConnectAccTrackAdapter.FromNearbyAircraft(7, callsign, 0, .02, 12000, 250, 270, clock.Now, 0), model);
    private TrafficTarget Target => Assert.Single(picture.Read().Targets, t => t.Track.TrackId == "SIM-7");

    private void Unverified()
    {
        var target = Target;
        Assert.Equal(AccTrafficSource.UnclassifiedAircraft, target.Track.Source);
        Assert.Equal(OriginConfidence.Unverified, target.Confidence);
        Assert.Empty(target.OriginProviders);
        Assert.False(SeatTraffic.Eligible(target, clock.Now));
        var seat = SeatTraffic.Read(picture, ControllerPosition.Tower, clock.Now);
        Assert.Empty(seat.Alerts);
        Assert.True(seat.Degraded);
    }

    [Theory]
    [InlineData(Ai)]
    [InlineData(Online)]
    public void ForgedCurrentEvidenceWithRealNameIdTimeAndCallsignIsRejected(AccTrafficSource source)
    {
        var forged = claim with { Source = source };
        Assert.False(picture.ReplaceEvidence([forged]));
        Assert.False(picture.TryPublishEvidence(null, observed, forged));
        Assert.False(picture.TryPublishEvidence(trusted, null, forged));
        Assert.False(picture.ReplaceProvider(trusted.Name, clock.Now, [Row() with
        {
            LinkedSimObjectId = 7, Track = Row().Track with { Source = source }
        }]));
        Unverified();
    }

    [Fact]
    public void UnregisteredProviderFromAnotherPictureCannotImpersonateRegisteredName()
    {
        var other = new TrafficPicture(out var foreign, clock);
        var impostor = foreign.Register(trusted.Name, Online, TrafficAccess.Evidence);
        var session = other.OpenSimConnectSession();
        session.ReplaceNearby(clock.Now, [Row()]);
        var ticket = session.Capture(impostor, "SIM-7");
        Assert.NotNull(ticket);
        Assert.Null(client.Capture(impostor, "SIM-7"));
        Assert.False(picture.TryPublishEvidence(impostor, ticket, claim));
        Assert.False(picture.TryPublishEvidence(trusted, ticket, claim));
        Assert.False(registry.Revoke(impostor));
        Unverified();
    }

    [Fact]
    public void ProviderCapabilityMismatchOrAlteredIdentityCannotChangeSnapshot()
    {
        var second = registry.Register("second", Online, TrafficAccess.Evidence);
        var positions = registry.Register("positions", Online, TrafficAccess.Positions);
        Assert.Null(client.Capture(positions, "SIM-7"));
        Assert.False(picture.TryPublishEvidence(second, observed, claim with { Provider = second.Name }));
        Assert.False(picture.TryPublishEvidence(positions, observed, claim with { Provider = positions.Name }));
        foreach (var invalid in new[]
        {
            claim with { Provider = "unknown" }, claim with { TrackId = "SIM-8" },
            claim with { Callsign = "NEW" }, claim with { Source = Ai },
            claim with { ObservedAt = clock.Now.AddSeconds(1) },
            claim with { ObservedAt = clock.Now.AddSeconds(-1) },
            claim with { ObservedAt = clock.Now.AddSeconds(-7) }
        }) Assert.False(picture.TryPublishEvidence(trusted, observed, invalid));
        Assert.False(picture.TryReplaceProvider(trusted, clock.Now, [Row()]));
        Assert.False(picture.TryReplaceProvider(positions, clock.Now, [Row() with { AiTrafficState = "enroute" }]));
        Assert.False(picture.TryReplaceProvider(positions, clock.Now, [Row() with { LinkedSimObjectId = 7 }]));
        Assert.False(picture.TryReplaceProvider(positions, clock.Now, [Row() with { Track = Row().Track with { Source = Ai } }]));
        Assert.Equal(2, picture.Read().Targets.Count);
        Unverified();
    }

    [Fact]
    public void RegisteredProviderCanConfirmOnceButReplayAndAnonymousWithdrawalCannotRenewOrErase()
    {
        Assert.True(picture.TryPublishEvidence(trusted, observed, claim));
        var frozen = Target;
        Assert.Equal(Online, frozen.Track.Source);
        Assert.Single(SeatTraffic.Read(picture, ControllerPosition.Tower, clock.Now).Alerts);
        Assert.False(picture.ReplaceEvidence([]));
        Assert.False(picture.TryPublishEvidence(trusted, observed, claim));
        Assert.False(picture.TryPublishEvidence(trusted, client.Capture(trusted, "SIM-7"), claim));
        Assert.Equal(Online, Target.Track.Source);
        clock.Advance(4);
        client.ReplaceNearby(clock.Now, [Row()]);
        Assert.False(picture.TryPublishEvidence(trusted, observed, claim with { ObservedAt = clock.Now }));
        clock.Advance(3);
        Unverified();
        Assert.Equal(Online, frozen.Track.Source);
    }

    [Fact]
    public void DelayedCallbackCannotFollowAYoungerFixOrUseARewrittenTimestamp()
    {
        clock.Advance();
        client.ReplaceNearby(clock.Now, [Row()]);
        Assert.False(picture.TryPublishEvidence(trusted, observed, claim));
        Assert.False(picture.TryPublishEvidence(trusted, observed, claim with { ObservedAt = clock.Now }));
        var current = client.Capture(trusted, "SIM-7");
        Assert.False(picture.TryPublishEvidence(trusted, current, claim));
        Unverified();
        Assert.True(picture.TryPublishEvidence(trusted, current, claim with { ObservedAt = clock.Now }));
    }

    [Fact]
    public void ReconnectRejectsOldGrantAndOldClientEvenForSameIdentity()
    {
        Assert.True(picture.TryPublishEvidence(trusted, observed, claim));
        client.Disconnect();
        Assert.False(picture.TryPublishEvidence(trusted, observed, claim));
        clock.Advance();
        var current = picture.OpenSimConnectSession();
        current.ReplaceNearby(clock.Now, [Row()]);
        client.Disconnect();
        Assert.Null(client.Capture(trusted, "SIM-7"));
        Assert.False(picture.TryPublishEvidence(trusted, observed, claim with { ObservedAt = clock.Now }));
        Unverified();
        Assert.True(picture.TryPublishEvidence(trusted, current.Capture(trusted, "SIM-7"),
            claim with { ObservedAt = clock.Now }));
    }

    [Theory]
    [InlineData("withdraw")]
    [InlineData("expire")]
    [InlineData("callsign")]
    [InlineData("model")]
    [InlineData("missing-model")]
    public void ObjectReuseDoesNotReviveProofOnReturnToOriginalIdentity(string change)
    {
        Assert.True(picture.TryPublishEvidence(trusted, observed, claim));
        clock.Advance();
        switch (change)
        {
            case "withdraw": client.ReplaceNearby(clock.Now, []); break;
            case "expire": clock.Advance(7); break;
            case "callsign": client.ReplaceNearby(clock.Now, [Row("NEW")]); break;
            case "model": client.ReplaceNearby(clock.Now, [Row(model: "B738")]); break;
            case "missing-model": client.ReplaceNearby(clock.Now, [Row(model: null)]); break;
        }
        clock.Advance();
        client.ReplaceNearby(clock.Now, [Row()]);
        Assert.False(picture.TryPublishEvidence(trusted, observed, claim));
        Assert.False(picture.TryPublishEvidence(trusted, observed, claim with { ObservedAt = clock.Now }));
        Unverified();
    }

    [Fact]
    public void RevokeAndReRegisterDoNotResurrectRetiredCapability()
    {
        Assert.True(picture.TryPublishEvidence(trusted, observed, claim));
        Assert.True(registry.Revoke(trusted));
        var replacement = registry.Register("directory", Online, TrafficAccess.Evidence);
        Assert.False(picture.TryPublishEvidence(trusted, observed, claim));
        Assert.False(picture.TryPublishEvidence(replacement, observed, claim));
        Assert.Null(client.Capture(trusted, "SIM-7"));
        Unverified();
        picture.Reset();
        clock.Advance();
        var next = picture.OpenSimConnectSession();
        next.ReplaceNearby(clock.Now, [Row()]);
        Assert.Null(next.Capture(replacement, "SIM-7"));
        Unverified();
    }

    [Fact]
    public void MixedSourceIsolationKeepsIndependentFeedWhenNativeObjectExpiresFirst()
    {
        var backup = registry.Register("backup", Online, TrafficAccess.Positions | TrafficAccess.NativeLink);
        var binding = client.Capture(backup, "SIM-7");
        Assert.NotNull(binding);
        clock.Advance(4);
        var linked = Row() with { Track = Row().Track with { Source = Online, TrackId = "B" },
            LinkedSimObjectId = 7, Binding = binding };
        Assert.True(picture.TryReplaceProvider(backup, clock.Now, [linked]));
        clock.Advance(3);
        client.ReplaceNearby(clock.Now, [Row()]);
        Assert.False(picture.TryReplaceProvider(backup, clock.Now, [linked with
            { Track = linked.Track with { UpdatedAtUtc = clock.Now } }]));
        Unverified();
        var external = Assert.Single(picture.Read().Targets, x => x.PositionProvider == "backup");
        Assert.Equal(Online, external.Track.Source);
        Assert.Equal(linked.Track.UpdatedAtUtc, external.Track.UpdatedAtUtc);
        client.Disconnect();
        Assert.Equal(external.Track, Assert.Single(picture.Read().RadarTracks));
    }

    [Fact]
    public void SimultaneousReplaysCommitExactlyOnce()
    {
        var successes = 0;
        Parallel.For(0, 32, i =>
        {
            if (picture.TryPublishEvidence(trusted, observed, claim))
                Interlocked.Increment(ref successes);
        });
        Assert.Equal(1, successes);
        Assert.Equal(Online, Target.Track.Source);
        Assert.Single(Target.OriginProviders);
    }

    [Fact]
    public void DuplicateAndReservedRegistrationsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => registry.Register("DIRECTORY", Ai, TrafficAccess.Evidence));
        foreach (var name in new[] { "SimConnect", "SimConnect.AI", "SimConnect.User", " " })
            Assert.Throws<ArgumentException>(() => registry.Register(name, Ai, TrafficAccess.Evidence));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            registry.Register("bad", AccTrafficSource.OwnAircraft, TrafficAccess.Positions));
    }

    [Fact]
    public void LegacyNearbyInputCannotSelfCertifyWithAnAiState()
    {
        var standalone = new TrafficPicture(clock);
        standalone.ReplaceNearby(clock.Now, [Row() with { AiTrafficState = "enroute" }]);
        Assert.Equal(OriginConfidence.Unverified, Assert.Single(standalone.Read().Targets).Confidence);
    }

    [Fact]
    public void ReplayingLinkedRowWithANewBatchTimeCannotUndoProviderWithdrawal()
    {
        var feed = registry.Register("linked", Online, TrafficAccess.Positions | TrafficAccess.NativeLink);
        var row = Row() with
        {
            Track = Row().Track with { Source = Online },
            Binding = client.Capture(feed, "SIM-7"), LinkedSimObjectId = 7
        };
        Assert.True(picture.TryReplaceProvider(feed, clock.Now, [row]));
        Assert.Equal(Online, Target.Track.Source);
        clock.Advance();
        Assert.True(picture.TryReplaceProvider(feed, clock.Now, []));
        clock.Advance();
        Assert.False(picture.TryReplaceProvider(feed, clock.Now, [row]));
        Unverified();
    }

    [Fact]
    public void ConcurrentRevokeAndLateCallbackLeaveNoClassification()
    {
        Parallel.Invoke(() => registry.Revoke(trusted),
            () => picture.TryPublishEvidence(trusted, observed, claim));
        Unverified();
    }
}
