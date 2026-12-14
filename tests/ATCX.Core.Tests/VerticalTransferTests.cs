using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using Xunit;
using static ATCX.Core.Domain.ControllerPosition;
using Input = ATCX.Core.Continuity.SimulationInput;

namespace ATCX.Core.Tests;

// Fictional geometry and training inputs, not a real sector or frequency.
public sealed class VerticalTransferTests : ISimulationController
{
    private static readonly OperationalContext Context = new("ZSJN", null, true, false, true, true, true,
        AuthorityMode.AuthorizedSimulation);
    private static readonly ClearanceInstruction Lower = new(ClearanceKind.Descend, AltitudeFeet: 5000);
    private const Language En = Language.InternationalEnglish;
    private readonly SimulationControllerDriver driver;
    private FlightAutomation Auto => driver.Automation;
    private ClearanceSession Control => Auto.Clearances;
    private Func<SimulationFrame, Input?>? pending;
    private DateTimeOffset now = DateTimeOffset.UnixEpoch;
    private VerticalIssuer? lastSigner;

    public VerticalTransferTests()
    {
        var s = new FlightContinuityEngine(new("ZBAD", "ZSJN", "CCA1234", "A320"));
        for (var i = 1; i <= (int)FlightPhase.Descent; i++) s.Report((FlightPhase)i, now, En);
        driver = new(s, this, resumedAt: now);
        static AccSector Sector(string id, int x) =>
            new(id, id, "SIM", "TRAIN", AccAltitudeBand.High, 0, 40000,
                [new(0, x), new(0, x + 2), new(2, x + 2), new(2, x)]);
        Auto.ConfigureAirspace(new AccSectorDirectory([Sector("A", 0), Sector("B", 2)]), Track(1).TrackId);
    }

    public bool VerifyReference(FlightIdentity flight, NavigationEvidence nav, ClearanceInstruction instruction) => false;

    public Input? Poll(SimulationFrame frame)
    {
        lastSigner = frame.VerticalOwner;
        return pending?.Invoke(frame);
    }

    private AccRadarTrack Track(int lon) =>
        SimConnectAccTrackAdapter.FromOwnAircraft(1, lon, 15000, 250, 90, now, "CCA1234");

    private void Fix(int? lon)
    {
        now = now.AddSeconds(1);
        Auto.Session.Inputs.Publish(FlightSource.Simulator, new(now, false, 15000, 0, 250), now);
        if (lon.HasValue) Auto.ObserveAirspace(Track(lon.Value), now);
    }

    private void PollOnce(Func<SimulationFrame, Input?>? action = null)
    {
        pending = action;
        driver.Tick(now, En);
        pending = null;
    }

    private VerticalIssuer AcquireA()
    {
        Fix(1);
        Fix(1);
        var id = Auto.SectorOfferId;
        Assert.True(Auto.ReviewSector(id, "A", AccHandoffStatus.Accepted, now));
        PollOnce();
        Assert.Null(lastSigner);
        Assert.True(Auto.ReviewSector(id, "A", AccHandoffStatus.Completed, now));
        PollOnce();
        Assert.Equal("A", lastSigner!.Sector);
        return lastSigner;
    }

    [Fact]
    public void AcceptedSeatIsNotOwnerAndOldSeatCannotIssueAmendFinishOrCancel()
    {
        var prior = AcquireA();
        PollOnce(f => new Input.Offer(f, Approach));
        var id = Auto.Handoffs.Id;
        PollOnce(f => new Input.Respond(f, id, Approach, AccHandoffStatus.Accepted));
        Assert.Equal(Center, Auto.Handoffs.Owner);
        PollOnce(f => new Input.Issue(f, 1, Lower, Context, prior));
        Assert.Null(Control.Current);
        Assert.Null(lastSigner);
        PollOnce(f => new Input.Respond(f, id, Approach, AccHandoffStatus.Completed));
        Assert.Equal(Approach, Auto.Handoffs.Owner);
        PollOnce(f => new Input.Issue(f, 2, Lower, Context, prior));
        Assert.Null(Control.Current);
        var current = lastSigner!;
        Assert.Equal(Approach, current.Seat);
        Assert.Null(current.Sector);
        PollOnce(f => new Input.Issue(f, 3, Lower, Context));
        Assert.Null(Control.Current);
        PollOnce(f => new Input.Issue(f, 4, Lower, Context, current));
        PollOnce(f => new Input.Readback(f, 4, "CCA1234", Lower, Context));
        Assert.NotNull(Control.GetVerifiedAltitude(now));
        PollOnce(f => new Input.AmendAltitude(f, 4, 5, Lower with { AltitudeFeet = 6000 }, Context, prior));
        PollOnce(f => new Input.Finish(f, 4, Context, prior));
        PollOnce(f => new Input.Cancel(f, 4, prior));
        Assert.Contains(Control.AltitudeAudit, entry => entry.Action == AltitudeAction.Amend &&
            entry.Id == 5 && entry.Failure == ClearanceFailure.Unauthorized);
        Assert.Equal(ClearanceFailure.Unauthorized, Control.AltitudeAudit.Last().Failure);
        Assert.Equal(4, Control.GetVerifiedAltitude(now)!.Id);
        Assert.Equal(5000, Control.Current!.Instruction.AltitudeFeet);
        PollOnce(f => new Input.Cancel(f, 4, current));
        Assert.Equal(ClearanceStatus.Cancelled, Control.Current.Status);
    }

    [Fact]
    public void LiveSectorMustRemainPairedAndCompleteTransferBeforeNewAuthority()
    {
        var original = AcquireA();
        PollOnce(f => new Input.Issue(f, 1, Lower, Context, original));
        Fix(1);
        PollOnce(f => new Input.Readback(f, 1, "CCA1234", Lower, Context));
        Fix(1);
        Assert.NotNull(Control.GetVerifiedAltitude(now));
        Assert.False(Auto.Offer(Approach, now));
        Fix(3);
        Assert.Null(Control.GetVerifiedAltitude(now));
        Assert.Equal(ClearanceStatus.Interrupted, Control.Current!.Status);
        Fix(3);
        var id = Auto.SectorOfferId;
        Assert.True(Auto.ReviewSector(id, "B", AccHandoffStatus.Accepted, now));
        PollOnce(f => new Input.Issue(f, 2, Lower, Context, original));
        Assert.Null(lastSigner);
        Assert.Equal(1, Control.Current.Id);
        Assert.True(Auto.ReviewSector(id, "B", AccHandoffStatus.Completed, now));
        PollOnce(f => new Input.Issue(f, 3, Lower, Context, original));
        Assert.Equal(1, Control.Current.Id);
        var next = lastSigner!;
        Assert.Equal("B", next.Sector);
        Assert.NotEqual(original.SectorRevision, next.SectorRevision);
        PollOnce(f => new Input.Issue(f, 4, Lower, Context, next));
        PollOnce(f => new Input.Readback(f, 4, "CCA1234", Lower, Context));
        Assert.NotNull(Control.GetVerifiedAltitude(now));
        PollOnce(f => new Input.Cancel(f, 4, original));
        Assert.NotNull(Control.GetVerifiedAltitude(now));
        Fix(null); // new simulator sample, but no verified paired radar track
        Assert.Null(Control.GetVerifiedAltitude(now));
        Assert.False(Control.TryIssue(5, Lower, Context, now));
        Assert.False(driver.Receive("request descent", En, now).IsOperationalClearance);
    }
}
