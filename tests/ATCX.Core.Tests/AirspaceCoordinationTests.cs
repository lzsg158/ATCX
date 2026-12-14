using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using Xunit;
using static ATCX.Core.Domain.ControllerPosition;

namespace ATCX.Core.Tests;

public sealed class AirspaceCoordinationTests
{
    private static readonly DateTimeOffset T = DateTimeOffset.UnixEpoch;
    private const Language En = Language.InternationalEnglish;
    private const Language Zh = Language.ChineseMandarin;
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");

    // Geometry is intentionally synthetic; mixed navigation cycles do not
    // establish sector ownership, nor are they required for pilot contact.
    private static FlightAutomation Departing()
    {
        var flight = new FlightContinuityEngine(Flight)
        {
            Navigation = new("ZBAD", "ZSJN", "2001", "2610")
        };
        foreach (var phase in new[] { FlightPhase.Pushback, FlightPhase.TaxiOut,
            FlightPhase.Takeoff, FlightPhase.Climb })
            flight.Report(phase, T, En);
        var automation = new FlightAutomation(flight, resumedAt: T);
        static AccSector Sector(string id, int west) =>
            new(id, id, "SIM", "TRAIN", AccAltitudeBand.High, 0, 40000,
                [new(0, west), new(0, west + 2), new(2, west + 2), new(2, west)]);
        automation.ConfigureAirspace(new AccSectorDirectory([Sector("A", 0), Sector("B", 2)]),
            Track(0).TrackId);
        return automation;
    }

    private static AccRadarTrack Track(int second, double lon = 1) =>
        SimConnectAccTrackAdapter.FromOwnAircraft(1, lon, 18000, 250, 90, T.AddSeconds(second), Flight.Callsign);

    private static SectorStatus? Feed(FlightAutomation a, int second, double lon = 1)
    {
        var at = T.AddSeconds(second);
        a.Session.Inputs.Publish(FlightSource.Simulator, new(at, false, 18000, 0, 250), at);
        return a.ObserveAirspace(Track(second, lon), at);
    }

    private static void Prepare(FlightAutomation a, string name, int second, double lon = 1)
    {
        Assert.Equal(SectorStatus.Confirming, Feed(a, second - 1, lon));
        Assert.Equal(SectorStatus.Offered, Feed(a, second, lon));
        var at = T.AddSeconds(second);
        Assert.Equal(name, a.SectorOffer!.ToSectorId);
        var id = a.SectorOfferId;
        Assert.False(a.ReviewSector(id, name, AccHandoffStatus.Completed, at));
        Assert.True(a.ReviewSector(id, name, AccHandoffStatus.Accepted, at));
        Assert.True(a.ReviewSector(id, name, AccHandoffStatus.Completed, at));
        Assert.False(a.ReviewSector(id, name, AccHandoffStatus.Completed, at));
    }

    private static void Transfer(FlightAutomation a, ControllerPosition target, int second)
    {
        var at = T.AddSeconds(second);
        var id = a.Handoffs.Id;
        Assert.Equal(target, a.Handoffs.Target);
        Assert.True(a.Accept(id, target, at));
        Assert.NotEqual(target, a.Handoffs.Owner);
        Assert.True(a.Complete(id, target, at));
        Assert.Equal(target, a.Handoffs.Owner);
    }

    [Fact]
    public void Cca1234DepartureToAccAcrossBoundaryToApproachUsesSeparateHandshakes()
    {
        var a = Departing();
        Prepare(a, "A", 2);
        Assert.Null(a.ActiveSector);
        var contact = a.Receive("established in cruise", En, T.AddSeconds(2));
        Assert.Equal(NavigationMode.Mismatch, contact.Navigation);
        Assert.Contains("Training sector A", contact.Message);
        Assert.False(contact.IsOperationalClearance);
        Assert.Equal(Departure, a.Handoffs.Owner);
        Transfer(a, Center, 2);
        Assert.Equal("A", a.ActiveSector);
        Prepare(a, "B", 4, 3);
        Assert.Equal("B", a.ActiveSector);
        a.Receive("开始下降", Zh, T.AddSeconds(4));
        Assert.False(a.Handoffs.IsPending);
        Feed(a, 5, 3);
        a.Receive("开始进近", Zh, T.AddSeconds(5));
        Assert.Equal("B", a.ActiveSector);
        Transfer(a, Approach, 5);
        Assert.Null(a.ActiveSector);
        Assert.Null(a.Clearances.Current);
    }

    [Fact]
    public void MissingWrongOrConflictingOwnshipCannotNominateAccAndContactContinues()
    {
        var a = Departing();
        var call = a.Receive("进入巡航", Zh, T);
        Assert.Contains("等待核实扇区", call.Message);
        Assert.False(a.Offer(Center, T));
        Assert.Null(a.SectorOffer);
        var at = T.AddSeconds(1);
        a.Session.Inputs.Publish(FlightSource.Simulator, new(at, false, 18000, 0, 250), at);
        foreach (var bad in new[] { Track(1) with { Source = AccTrafficSource.AiAircraft },
            Track(1) with { TrackId = "OTHER" }, Track(1) with { Callsign = "OTHER" },
            Track(1) with { AltitudeFeet = 18001 }, Track(0) })
            Assert.Equal(SectorStatus.NeedsData, a.ObserveAirspace(bad, at));
        Assert.NotNull(a.Tick(T.AddMinutes(1), En));
        Assert.Equal(Departure, a.Handoffs.Owner);
        Assert.False(a.Handoffs.IsPending);
        Prepare(a, "A", 62);
        a.Tick(T.AddSeconds(62), En);
        Transfer(a, Center, 62);
    }

    [Fact]
    public void LostTelemetryCancelsAcceptedSeatTransferBeforeCompletion()
    {
        var a = Departing();
        Prepare(a, "A", 2);
        var now = T.AddSeconds(2);
        a.Receive("进入巡航", Zh, now);
        var id = a.Handoffs.Id;
        Assert.True(a.Accept(id, Center, now));
        a.Session.Inputs.Publish(FlightSource.Simulator, null, now);
        Assert.False(a.Complete(id, Center, now));
        Assert.Equal(Departure, a.Handoffs.Owner);
        Assert.False(a.Handoffs.IsPending);
        Assert.Null(a.ActiveSector);
        Assert.Contains("Awaiting verified sector", a.Tick(now, En)!.Message);
        Feed(a, 3);
        a.Tick(T.AddSeconds(3), En);
        Assert.NotEqual(id, a.Handoffs.Id);
        Transfer(a, Center, 3);
    }

    [Fact]
    public void SectorAndClearanceMutuallyExcludeAndLinkInterruptionRevokesPendingReview()
    {
        var a = Departing();
        var context = new OperationalContext("ZBAD", null, true, false, true, true, true,
            AuthorityMode.AuthorizedSimulation);
        var climb = new ClearanceInstruction(ClearanceKind.Climb, AltitudeFeet: 23000);
        Feed(a, 1);
        Feed(a, 2);
        var now = T.AddSeconds(2);
        var id = a.SectorOfferId;
        Assert.False(a.Clearances.TryIssue(1, climb, context, now));
        Assert.Equal(ClearanceFailure.WrongOwnerOrPhase, a.Clearances.Failure);
        Assert.False(a.Offer(Center, now));
        Assert.True(a.ReviewSector(id, "A", AccHandoffStatus.Accepted, now));
        a.SetConnected(false, now);
        a.SetConnected(true, T.AddSeconds(3));
        Assert.False(a.ReviewSector(id, "A", AccHandoffStatus.Completed, T.AddSeconds(3)));
        Assert.Null(a.SectorOffer);
        Feed(a, 4);
        Assert.True(a.Clearances.TryIssue(2, climb, context, T.AddSeconds(4)));
        Assert.Equal(SectorStatus.Blocked, Feed(a, 5));
        Assert.Null(a.SectorOffer);
        Assert.False(a.Offer(Center, T.AddSeconds(5)));
        Assert.True(a.Clearances.TryCancel(2, T.AddSeconds(5)));
        Prepare(a, "A", 7);
    }

    [Fact]
    public void DirectReapproachAfterGoAroundDoesNotReuseAccEvidenceOrStall()
    {
        var a = Departing();
        Prepare(a, "A", 2);
        var at = T.AddSeconds(2);
        a.Receive("进入巡航", Zh, at);
        Transfer(a, Center, 2);
        Feed(a, 3);
        at = T.AddSeconds(3);
        a.Receive("开始下降", Zh, at);
        a.Receive("开始进近", Zh, at);
        Transfer(a, Approach, 3);
        a.Receive("最后进近", Zh, at);
        Transfer(a, Tower, 3);
        a.Receive("复飞", Zh, at);
        Transfer(a, Departure, 3);
        Assert.True(a.Session.InGoAround);
        Assert.False(a.Offer(Center, at));
        a.Receive("开始进近", Zh, at);
        Transfer(a, Approach, 3);
        Assert.Null(a.ActiveSector);
        Assert.Null(a.SectorOffer);
    }

    [Fact]
    public void LateFixCannotEraseAValidPendingReviewAndOutsideCoverageBlocksNewAccClearances()
    {
        var a = Departing();
        Feed(a, 1);
        Feed(a, 2);
        var at = T.AddSeconds(2);
        var id = a.SectorOfferId;
        Assert.True(a.ReviewSector(id, "A", AccHandoffStatus.Accepted, at));
        Assert.False(a.ReviewSector(id, "B", AccHandoffStatus.Completed, at.AddDays(1)));
        Assert.Equal(SectorStatus.Accepted, a.ObserveAirspace(Track(1, 3), at));
        Assert.True(a.ReviewSector(id, "A", AccHandoffStatus.Completed, at));
        a.Receive("进入巡航", Zh, at);
        Transfer(a, Center, 2);
        var context = new OperationalContext("ZSJN", null, true, false, true, true, true,
            AuthorityMode.AuthorizedSimulation);
        var descent = new ClearanceInstruction(ClearanceKind.Descend, AltitudeFeet: 6000);
        Assert.Equal(SectorStatus.Outside, Feed(a, 3, 5));
        Assert.False(a.Clearances.TryIssue(1, descent, context, T.AddSeconds(3)));
        Assert.Equal(ClearanceFailure.WrongOwnerOrPhase, a.Clearances.Failure);
        Assert.Null(a.ActiveSector);
        Assert.Equal(SectorStatus.Owned, Feed(a, 4));
        Assert.True(a.Clearances.TryIssue(2, descent, context, T.AddSeconds(4)));
    }

    [Fact]
    public void ReconnectionBetweenTicksCannotMixSamplesOrResurrectSeatOffer()
    {
        var a = Departing();
        Feed(a, 1);
        a.Session.Inputs.Publish(FlightSource.Simulator, null, T.AddSeconds(2));
        Assert.Equal(SectorStatus.Confirming, Feed(a, 3));
        Assert.Null(a.SectorOffer);
        Feed(a, 4);
        var now = T.AddSeconds(4);
        Assert.True(a.ReviewSector(a.SectorOfferId, "A", AccHandoffStatus.Accepted, now));
        Assert.True(a.ReviewSector(a.SectorOfferId, "A", AccHandoffStatus.Completed, now));
        a.Receive("进入巡航", Zh, now);
        var id = a.Handoffs.Id;
        Assert.True(a.Handoffs.Reject(id, Center, now));
        a.Tick(now, Zh);
        Assert.False(a.Handoffs.IsPending);
        Feed(a, 5);
        a.Tick(T.AddSeconds(5), Zh);
        Assert.NotEqual(id, a.Handoffs.Id);
        Assert.False(a.Accept(id, Center, T.AddSeconds(5)));
        Transfer(a, Center, 5);
    }
}
