using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Control;
using ATCX.Core.Engine;
using Xunit;
using static ATCX.Core.Tests.ApproachSequencerTests;

namespace ATCX.Core.Tests;

public sealed class GoAroundResequencerTests
{
    private static readonly DateTimeOffset T = DateTimeOffset.UnixEpoch;
    private const Language Zh = Language.ChineseMandarin;
    private const Language En = Language.InternationalEnglish;
    private static readonly TimeSpan Approach = TimeSpan.FromSeconds(60), Runway = TimeSpan.FromSeconds(100);

    private static FlightContinuityEngine Final()
    {
        var flight = new FlightContinuityEngine(new("ZBAD", "ZSJN", "CCA1234", "A320"))
        {
            Navigation = new("ZBAD", "ZSJN", "2001", "2610")
        };
        foreach (var phase in new[] { FlightPhase.Pushback, FlightPhase.TaxiOut, FlightPhase.Takeoff,
            FlightPhase.Climb, FlightPhase.Cruise, FlightPhase.Descent, FlightPhase.Approach, FlightPhase.Final })
            Assert.Equal(phase, flight.Report(phase, T, Zh).Phase);
        return flight;
    }

    private static GoAroundResequencer Queue(FlightContinuityEngine flight) =>
        new(new("ZSJN", Approach, Runway), flight, "OWN");

    private static ArrivalEstimate Own(DateTimeOffset t)
    {
        var own = Estimate("OWN", "S", "17L", 20, t);
        return own with { Track = own.Track with { Source = AccTrafficSource.OwnAircraft } };
    }

    private static ArrivalFrame Pair(DateTimeOffset t) => Frame(t, Own(t), Estimate("NEXT", "S", "17L", 90, t));

    [Fact]
    public void FlightHostUsesSharedTowerEvidenceAndNeverChangesOwnerOrIssuesAClearance()
    {
        var host = new FlightAutomation(Final(), resumedAt: T);
        Assert.Equal(ArrivalStatus.IncompleteTraffic, host.EvaluateArrivals(Pair(T), T).Status);
        Assert.False(host.TryBindArrivals("", Approach, Runway));
        Assert.True(host.TryBindArrivals("OWN", Approach, Runway));
        Assert.False(host.TryBindArrivals("OTHER", Approach, Runway));
        Assert.Equal(ArrivalStatus.RunwayUnavailable, host.EvaluateArrivals(Pair(T), T).Status);
        Assert.True(host.Runway.Publish(Open("17L", T), T));
        var t = T.AddSeconds(1);
        Assert.Equal("OWN", host.EvaluateArrivals(Pair(t), t).Slots[0].TrackId);
        var owner = host.Handoffs.Owner;
        t = t.AddSeconds(1);
        host.Receive("going around", En, t);
        Assert.True(host.AwaitingArrivalReentry);
        Assert.Equal("NEXT", Assert.Single(host.EvaluateArrivals(Pair(t), t).Slots).TrackId);
        t = t.AddSeconds(1);
        host.Receive("开始进近", Zh, t);
        Assert.Equal("OWN", host.EvaluateArrivals(Pair(t), t).Slots[1].TrackId);
        Assert.False(host.AwaitingArrivalReentry);
        Assert.Equal(owner, host.Handoffs.Owner);
        Assert.Null(host.Clearances.Current);
        host.Runway.Withdraw("ZSJN", "17L", t);
        Assert.Empty(host.EvaluateArrivals(Pair(t), t).Slots);
        Assert.True(host.AwaitingArrivalReentry);
        Assert.Equal(ArrivalStatus.OutOfOrder, host.EvaluateArrivals(Pair(T), T).Status);
    }

    [Fact]
    public void GoAroundInterruptsTowerReservationAndMustNotReuseItsClearObservation()
    {
        var flight = Final();
        flight.Inputs.Publish(FlightSource.Simulator, new(T, false, 950, -200, 130), T);
        var host = new FlightAutomation(flight, resumedAt: T);
        Assert.True(host.TryBindArrivals("OWN", Approach, Runway));
        Assert.True(host.Runway.Publish(Open("17L", T), T));
        Assert.True(host.Clearances.TryIssueRunway(1, ClearanceKind.Land, "17L", host.Runway, T));
        Assert.Equal(ArrivalStatus.RunwayUnavailable, host.EvaluateArrivals(Pair(T), T).Status);

        var t = T.AddSeconds(1);
        host.Receive("复飞", Zh, t);
        Assert.Equal(ClearanceStatus.Interrupted, host.Clearances.Current!.Status);
        Assert.Equal(RunwayStatus.Unknown, host.Runway.Inspect("ZSJN", "17L", t));
        Assert.Empty(host.EvaluateArrivals(Pair(t), t).Slots);
        Assert.False(host.Runway.Publish(Open("17L", T), t));
        t = t.AddSeconds(1);
        Assert.True(host.Runway.Publish(Open("17L", t), t));
        host.Receive("on approach", En, t);
        Assert.Equal("OWN", host.EvaluateArrivals(Pair(t), t).Slots[1].TrackId);
        Assert.Equal(ClearanceStatus.Interrupted, host.Clearances.Current.Status);
    }

    [Fact]
    public void LateFrameOrRetaggedOldEstimateDoesNotDisplaceAnAlreadyRejoinedFlight()
    {
        var flight = Final();
        flight.Report(FlightPhase.Climb, T, Zh);
        var t = T.AddSeconds(2);
        flight.Report(FlightPhase.Approach, t, Zh);
        var queue = Queue(flight);
        Assert.Equal("OWN", queue.Evaluate(Pair(t), t).Slots[1].TrackId);
        Assert.Equal(ArrivalStatus.OutOfOrder, queue.Evaluate(Pair(T.AddMinutes(-1)), t).Status);
        var later = t.AddSeconds(1);
        var old = Own(later) with { EstimatedAtUtc = T.AddSeconds(1) };
        Assert.Equal(ArrivalStatus.OutOfOrder, queue.Evaluate(Frame(later, old), later).Status);
        Assert.False(queue.AwaitingReentry);
        var newTraffic = Frame(later, Own(later), Estimate("NEW", "S", "17L", 360, later));
        Assert.Equal("OWN", queue.Evaluate(newTraffic, later).Slots[0].TrackId);
    }

    [Fact]
    public void ConfirmedMissedApproachReleasesSlotAndRejoinsOnlyOnceBehindCurrentTraffic()
    {
        var flight = Final();
        var dialogue = new FlightDialogue(flight);
        var queue = Queue(flight);
        Assert.Equal("OWN", queue.Evaluate(Pair(T), T).Slots[0].TrackId);
        var missed = T.AddSeconds(1);
        Assert.Equal(FlightPhase.Climb, dialogue.Receive("复飞", Zh, missed).Phase);
        Assert.True(queue.AwaitingReentry);
        var available = Assert.Single(queue.Evaluate(Pair(missed), missed).Slots);
        Assert.Equal("NEXT", available.TrackId);
        Assert.Equal(TimeSpan.Zero, available.Delay);
        dialogue.Receive("going around", En, missed.AddSeconds(1));
        Assert.Equal(missed, flight.LastGoAroundAt);

        var t = T.AddSeconds(3);
        var contact = dialogue.Receive("on approach", En, t);
        Assert.Equal(NavigationMode.Mismatch, contact.Navigation);
        Assert.False(contact.IsOperationalClearance);
        var frame = Pair(t);
        var rejoined = queue.Evaluate(frame, t);
        Assert.False(queue.AwaitingReentry);
        Assert.False(rejoined.IsOperationalClearance);
        Assert.Equal(new[] { "NEXT", "OWN" }, rejoined.Slots.Select(x => x.TrackId));
        Assert.Equal(t.AddSeconds(190), rejoined.Slots[1].ScheduledUtc);
        Assert.Equal(rejoined.Slots, queue.Evaluate(Pair(t), t).Slots);

        var next = t.AddSeconds(1);
        var extra = Frame(next, Own(next), Estimate("NEXT", "S", "17L", 90, next),
            Estimate("NEW", "S", "17L", 360, next));
        Assert.Equal(new[] { "NEXT", "OWN", "NEW" }, queue.Evaluate(extra, next).Slots.Select(x => x.TrackId));
        Assert.Equal(ArrivalStatus.OutOfOrder, queue.Evaluate(frame, next).Status);
        dialogue.Receive("going around", En, next);
        Assert.True(queue.AwaitingReentry);
        Assert.DoesNotContain(queue.Evaluate(extra, next).Slots, x => x.TrackId == "OWN");
    }

    [Fact]
    public void MissedDuringRadarGapCannotRecycleOldEstimateOrOldTrack()
    {
        var flight = Final();
        var queue = Queue(flight);
        var dialogue = new FlightDialogue(flight);
        var missed = T.AddSeconds(1);
        dialogue.Receive("going around", En, missed);
        dialogue.Receive("开始进近", Zh, T.AddSeconds(2));
        // No radar frames arrived during either transition.
        var t = T.AddSeconds(2);
        var oldEstimate = Own(t) with { EstimatedAtUtc = missed };
        Assert.Equal(ArrivalStatus.OutOfOrder, queue.Evaluate(Frame(t, oldEstimate), t).Status);
        t = t.AddSeconds(1);
        var oldTrack = Own(t) with { Track = Own(missed).Track };
        Assert.Equal(ArrivalStatus.OutOfOrder, queue.Evaluate(Frame(t, oldTrack), t).Status);
        Assert.True(queue.AwaitingReentry);
        Assert.Equal(ArrivalStatus.IncompleteTraffic, queue.Evaluate(null, t).Status);
        Assert.Empty(queue.Evaluate(Pair(t), t).Slots);
        t = t.AddSeconds(1);
        Assert.Equal("OWN", queue.Evaluate(Pair(t), t).Slots[1].TrackId);
    }

    [Fact]
    public void WrongSourceWrongIdentityAndDuplicateTrackCannotHijackAReentry()
    {
        var flight = Final();
        var queue = Queue(flight);
        flight.Report(FlightPhase.Climb, T, En);
        flight.Report(FlightPhase.Approach, T.AddSeconds(1), En);
        var t = T.AddSeconds(1);
        var wrong = Estimate("OWN", "S", "17L", 20, t);
        Assert.Equal(ArrivalStatus.AmbiguousTrack, queue.Evaluate(Frame(t, wrong), t).Status);
        t = t.AddSeconds(1);
        var other = Own(t) with { Track = Own(t).Track with { Callsign = "CCA9999" } };
        Assert.Equal(ArrivalStatus.AmbiguousTrack, queue.Evaluate(Frame(t, other), t).Status);
        t = t.AddSeconds(1);
        var duplicate = Own(t) with { Runway = "17R" };
        Assert.Equal(ArrivalStatus.AmbiguousTrack, queue.Evaluate(Frame(t, Own(t), duplicate), t).Status);
        Assert.True(queue.AwaitingReentry);
        Assert.Throws<ArgumentException>(() => new GoAroundResequencer(new("ZBAD", Approach, Runway), flight, "OWN"));
    }

    [Fact]
    public void ResumeRequiresPostResumeEvidenceAndLandingRemovesTheSlot()
    {
        var original = Final();
        original.Report(FlightPhase.Climb, T, Zh);
        var resumed = new FlightContinuityEngine(original.Flight);
        var t = T.AddSeconds(1);
        Assert.True(resumed.TryResume(original.Capture(T), t, true));
        var queue = Queue(resumed);
        Assert.True(queue.AwaitingReentry);
        resumed.Report(FlightPhase.Approach, t, Zh);
        Assert.Equal(ArrivalStatus.OutOfOrder, queue.Evaluate(Pair(t), t).Status);
        t = t.AddSeconds(1);
        Assert.Equal("OWN", queue.Evaluate(Pair(t), t).Slots[1].TrackId);
        resumed.Report(FlightPhase.Landing, t, Zh);
        Assert.Equal("NEXT", Assert.Single(queue.Evaluate(Pair(t), t).Slots).TrackId);
        Assert.False(queue.AwaitingReentry);
    }
}
