using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

/// <summary>All boundaries and frequencies in these tests are synthetic.</summary>
public sealed class SectorHandoffTests
{
    private static readonly DateTimeOffset T = DateTimeOffset.UnixEpoch;

    private static AccSector Sector(string id, int west, int east, int floor = 0, int ceiling = 30000) =>
        new(id, id, "SIM", "TRAIN-" + id, AccAltitudeBand.Low, floor, ceiling,
            [new(0, west), new(0, east), new(5, east), new(5, west)]);

    private static AccRadarTrack Track(int second, double lon = 1, double altitude = 20000) =>
        SimConnectAccTrackAdapter.FromOwnAircraft(1, lon, altitude, 230, 90, T.AddSeconds(second), "CCA1234");

    private static SectorHandoff Session(params AccSector[] sectors) =>
        new(new AccSectorDirectory(sectors), Track(0).TrackId, "CCA1234");

    private static SectorStatus Observe(SectorHandoff h, int second, double lon = 1, double altitude = 20000) =>
        h.Observe(Track(second, lon, altitude), T.AddSeconds(second), false, true);

    private static SectorHandoff InWest()
    {
        var h = Session(Sector("WEST", 0, 2), Sector("EAST", 2, 4));
        Assert.Equal(SectorStatus.Confirming, Observe(h, 0));
        Assert.Equal(SectorStatus.Offered, Observe(h, 1));
        Assert.Null(h.Owner);
        Assert.True(h.Accept(h.Id, "WEST", T.AddSeconds(1), false, true));
        Assert.True(h.Complete(h.Id, "WEST", T.AddSeconds(1), false, true));
        return h;
    }

    [Fact]
    public void HorizontalCrossingRequiresStableEvidenceAndExplicitReceivingSector()
    {
        var h = InWest();
        Assert.Equal(SectorStatus.Confirming, Observe(h, 2, 2)); // exact shared edge
        Assert.Equal(SectorStatus.Confirming, Observe(h, 2, 2));
        Assert.Equal(SectorStatus.Owned, Observe(h, 3, 1.99)); // jitter
        Assert.Equal(SectorStatus.Confirming, Observe(h, 4, 2.1));
        Assert.Equal(SectorStatus.Offered, Observe(h, 5, 2.2));
        var id = h.Id;
        Assert.Equal("WEST", h.Pending!.FromSectorId);
        Assert.Equal("EAST", h.Pending.ToSectorId);
        Assert.Equal("TRAIN-EAST", h.Pending.Frequency);
        Assert.False(h.Complete(id, "EAST", T.AddSeconds(5), false, true));
        Assert.False(h.Accept(id, "WEST", T.AddSeconds(5), false, true));
        Assert.True(h.Accept(id, "EAST", T.AddSeconds(5), false, true));
        Assert.Equal("WEST", h.Owner);
        Assert.Equal(SectorStatus.Accepted, Observe(h, 6, 2.3));
        Assert.False(h.Complete(id, "EAST", T.AddSeconds(5), false, true));
        Assert.True(h.Complete(id, "EAST", T.AddSeconds(6), false, true));
        Assert.Equal("EAST", h.Owner);
        Assert.False(h.Complete(id, "EAST", T.AddSeconds(7), false, true));
    }

    [Fact]
    public void FloorsAreInclusiveAndCeilingsExclusive()
    {
        var h = Session(Sector("L", 0, 2, 0, 18000), Sector("H", 0, 2, 18000, 36000));
        Assert.Equal(SectorStatus.Confirming, Observe(h, 0, altitude: 17999));
        Assert.Equal("L", h.Candidate);
        Assert.Equal(SectorStatus.Confirming, Observe(h, 1, altitude: 18000));
        Assert.Equal("H", h.Candidate);
        Assert.Equal(SectorStatus.Offered, Observe(h, 2, altitude: 18000));
        Assert.Equal(SectorStatus.Outside, Observe(h, 3, altitude: 36000));
        Assert.Null(h.Pending);
        Assert.Null(h.Owner);
    }

    [Fact]
    public void EquivalentOverlapsRequireReviewButNarrowerBandWins()
    {
        var a = Sector("A", 0, 3);
        var b = Sector("B", 0, 4);
        foreach (var h in new[] { Session(a, b), Session(b, a) })
        {
            Assert.Equal(SectorStatus.Ambiguous, Observe(h, 0));
            Assert.NotEmpty(h.Reason);
            Assert.Null(h.Candidate);
        }
        var narrow = Session(a, b, Sector("LOW", 0, 2, 19000, 21000));
        Assert.Equal(SectorStatus.Confirming, Observe(narrow, 0));
        Assert.Equal("LOW", narrow.Candidate);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ActiveClearanceOrLinkLossVoidsAcceptedSectorButRetainsOwner(bool blocked, bool connected)
    {
        var h = InWest();
        Observe(h, 2, 3);
        Observe(h, 3, 3);
        var id = h.Id;
        Assert.True(h.Accept(id, "EAST", T.AddSeconds(3), false, true));
        Assert.False(h.Complete(id, "EAST", T.AddSeconds(4), blocked, connected));
        Assert.Equal(SectorStatus.Blocked, h.Status);
        Assert.Equal("WEST", h.Owner);
        Assert.Equal(SectorStatus.Confirming, Observe(h, 5, 3));
        Assert.Equal(SectorStatus.Offered, Observe(h, 6, 3));
        Assert.False(h.Accept(id, "EAST", T.AddSeconds(6), false, true));
        Assert.NotEqual(id, h.Id);
    }

    [Fact]
    public void MissingInvalidOrConflictingFixesAreRecoverableAndCannotAuthorize()
    {
        var h = InWest();
        foreach (var input in new AccRadarTrack?[] { null, Track(2) with { Callsign = "CES1234" },
            Track(2) with { TrackId = "OTHER" }, Track(2) with { Position = new(double.NaN, 1) },
            Track(2) with { AltitudeFeet = double.PositiveInfinity }, Track(5), Track(-7) })
            Assert.Equal(SectorStatus.NeedsData, h.Observe(input, T.AddSeconds(2), false, true));
        Assert.Equal(SectorStatus.Confirming, Observe(h, 3, 3));
        Assert.Equal(SectorStatus.Offered, Observe(h, 4, 3));
        Assert.Equal(SectorStatus.NeedsData, Observe(h, 4, 1));
        Assert.Null(h.Pending);
        Assert.Equal("WEST", h.Owner);
        Assert.Equal(SectorStatus.Owned, Observe(h, 5));
        Assert.True(h.Check(T.AddSeconds(11), false, true));
        Assert.False(h.Check(T.AddSeconds(12), false, true));
        Assert.Equal(SectorStatus.NeedsData, h.Status);
    }

    [Fact]
    public void LatePacketCannotRevokeOrAdvanceNewerEvidence()
    {
        var h = InWest();
        Observe(h, 2, 3);
        Assert.Equal(SectorStatus.Confirming, h.Observe(Track(-30), T.AddSeconds(3), false, true));
        Assert.Equal(SectorStatus.Offered, Observe(h, 4, 3));
        var id = h.Id;
        Assert.True(h.Accept(id, "EAST", T.AddSeconds(4), false, true));
        Assert.Equal(SectorStatus.Accepted, h.Observe(Track(2), T.AddSeconds(5), false, true));
        Assert.True(h.Complete(id, "EAST", T.AddSeconds(5), false, true));
        Assert.Equal("EAST", h.Owner);
    }

    [Fact]
    public void FreshTrackUpdatesNeverExtendAnUnansweredOffer()
    {
        var h = InWest();
        Observe(h, 2, 3);
        Observe(h, 3, 3);
        var id = h.Id;
        for (int second = 8; second < 63; second += 5)
            Assert.Equal(SectorStatus.Offered, Observe(h, second, 3));
        Assert.Equal(SectorStatus.Expired, Observe(h, 63, 3));
        Assert.False(h.Accept(id, "EAST", T.AddSeconds(63), false, true));
        Assert.Equal("WEST", h.Owner);
        Assert.Equal(SectorStatus.Confirming, Observe(h, 64, 3));
        Assert.Equal(SectorStatus.Offered, Observe(h, 65, 3));
        Assert.NotEqual(id, h.Id);
    }

    [Fact]
    public void RejectionReversalAndExpiredEvidenceCannotBeReplayed()
    {
        var h = InWest();
        Observe(h, 2, 3);
        Observe(h, 3, 3);
        var first = h.Id;
        Assert.True(h.Reject(first, "EAST", T.AddSeconds(3)));
        Assert.Equal(SectorStatus.Rejected, Observe(h, 3, 3));
        Assert.Equal(SectorStatus.Confirming, Observe(h, 4, 3));
        Assert.Equal(SectorStatus.Offered, Observe(h, 5, 3));
        Assert.False(h.Accept(first, "EAST", T.AddSeconds(5), false, true));
        Assert.True(h.Accept(h.Id, "EAST", T.AddSeconds(5), false, true));
        Assert.Equal(SectorStatus.Owned, Observe(h, 6));
        Assert.False(h.Complete(h.Id, "EAST", T.AddSeconds(6), false, true));
        Assert.Equal(SectorStatus.Confirming, Observe(h, 7, 3));
        Assert.Equal(SectorStatus.Offered, Observe(h, 8, 3));
        Assert.False(h.Accept(h.Id, "EAST", T.AddSeconds(15), false, true));
        Assert.Equal(SectorStatus.NeedsData, h.Status);
        Assert.Equal("WEST", h.Owner);
    }
}
