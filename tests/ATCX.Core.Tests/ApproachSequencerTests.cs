using ATCX.Core.Acc;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class ApproachSequencerTests
{
    private static readonly DateTimeOffset T = DateTimeOffset.UnixEpoch;
    private static readonly ApproachSequencer Planner = new("ZSJN", TimeSpan.FromSeconds(75), TimeSpan.FromSeconds(105));

    internal static RunwayEvidence Open(string runway, DateTimeOffset now) =>
        new(new("ZSJN", runway, true, false, true, true, true, AuthorityMode.AuthorizedSimulation), now, now, false);

    internal static ArrivalEstimate Estimate(string id, string stream, string runway, int seconds, DateTimeOffset now) =>
        new(new(id, "CCA1234", new(36, 117), 2700, 140, 170, AccTrafficSource.TrainingTarget, now),
            stream, runway, now, now.AddSeconds(seconds));

    internal static ArrivalFrame Frame(DateTimeOffset now, params ArrivalEstimate[] estimates) =>
        new(now, true, estimates, [Open("17L", now), Open("17R", now)]);

    [Fact]
    public void IndependentQueuesPropagateOnlyTheirOwnConstraints()
    {
        var a = Estimate("A", "North", "17L", 60, T);
        var b = Estimate("B", "NORTH", "17R", 65, T);
        var c = Estimate("C", "South", "17L", 75, T);
        var d = Estimate("D", "South", "17R", 80, T);
        var result = Planner.Evaluate(Frame(T, d, c, a, b), T);

        Assert.Equal(ArrivalStatus.Planned, result.Status);
        Assert.False(result.IsOperationalClearance);
        Assert.True(result.RequiresControllerApproval);
        Assert.Equal(new[] { "A", "B", "C", "D" }, result.Slots.Select(x => x.TrackId));
        Assert.Equal(new[] { 60d, 135, 165, 240 }, result.Slots.Select(x => (x.ScheduledUtc - T).TotalSeconds));
        Assert.Equal(new[] { 1, 2, 1, 2 }, result.Slots.Select(x => x.ApproachOrder));
        Assert.Equal(new[] { 1, 1, 2, 2 }, result.Slots.Select(x => x.RunwayOrder));
        Assert.Equal(TimeSpan.FromSeconds(160), result.Slots[3].Delay);
    }

    [Fact]
    public void SameCallsignIsNotIdentityAndExactDuplicateIsIdempotent()
    {
        var a = Estimate("A", "East", "17L", 120, T);
        var b = Estimate("B", "East", "17L", 120, T);
        var first = Planner.Evaluate(Frame(T, b, a, a), T);
        Assert.Equal(new[] { "A", "B" }, first.Slots.Select(x => x.TrackId));
        Assert.Equal(first.Slots, Planner.Evaluate(Frame(T, a, b), T).Slots);
        Assert.Equal(ArrivalStatus.AmbiguousTrack,
            Planner.Evaluate(Frame(T, a, a with { Runway = "17R" }), T).Status);
    }

    [Fact]
    public void SlotFloorAndIndependentResourcesDoNotBlockUnrelatedTraffic()
    {
        var held = Estimate("A", "East", "17L", 60, T) with { NotBeforeUtc = T.AddMinutes(5) };
        var next = Estimate("B", "East", "17L", 100, T);
        var parallel = Estimate("C", "West", "17R", 101, T);
        var plan = Planner.Evaluate(Frame(T, held, next, parallel), T);
        Assert.Equal(new[] { "B", "C", "A" }, plan.Slots.Select(x => x.TrackId));
        Assert.Equal(new[] { 0d, 0, 240 }, plan.Slots.Select(x => x.Delay.TotalSeconds));
    }

    [Fact]
    public void StaleMissingFutureAndPartialTrafficCannotSilentlyPromoteAnotherAircraft()
    {
        var a = Estimate("A", "E", "17L", 60, T);
        var b = Estimate("B", "E", "17L", 150, T);
        var good = Frame(T, a, b);
        foreach (var frame in new ArrivalFrame?[] { null, good with { Complete = false },
            good with { AtUtc = T.AddSeconds(1) }, good with { AtUtc = T.AddSeconds(-7) } })
        {
            var result = Planner.Evaluate(frame, T);
            Assert.Equal(ArrivalStatus.IncompleteTraffic, result.Status);
            Assert.Empty(result.Slots);
        }
        foreach (var bad in new[] { a with { Track = a.Track with { UpdatedAtUtc = T.AddSeconds(-7) } },
            a with { Track = a.Track with { Position = new(double.NaN, 0) } },
            a with { EstimatedAtUtc = T.AddSeconds(-7) }, a with { EstimatedAtUtc = T.AddSeconds(1) },
            a with { ThresholdEtaUtc = T.AddSeconds(-1) }, a with { Stream = "" } })
        {
            var result = Planner.Evaluate(Frame(T, bad, b), T);
            Assert.Equal(ArrivalStatus.InvalidEstimate, result.Status);
            Assert.Empty(result.Slots);
        }
        Assert.Equal(2, Planner.Evaluate(good, T).Slots.Count);
    }

    [Fact]
    public void RunwayOccupancyStalenessConflictsAndReciprocalEndsInvalidateThePlan()
    {
        var a = Estimate("A", "E", "17L", 60, T);
        var open = Open("17L", T);
        var occupied = open with { Context = open.Context with { RunwayOccupied = true } };
        foreach (var states in new RunwayEvidence[][] { [], [occupied], [Open("35R", T)],
            [open, Open("35R", T)], [open, occupied], [Open("17L", T.AddMinutes(-1))],
            [open with { ConflictingTraffic = null }], [open with { ConflictingTraffic = true }] })
        {
            var result = Planner.Evaluate(Frame(T, a) with { Runways = states }, T);
            Assert.Equal(ArrivalStatus.RunwayUnavailable, result.Status);
            Assert.Empty(result.Slots);
        }
        Assert.Single(Planner.Evaluate(Frame(T, a), T).Slots);
    }

    [Fact]
    public void SharedTowerOccupancyAndWithdrawalOverrideEvenAFreshFrame()
    {
        var gate = new RunwaySafetyGate();
        var planner = new ApproachSequencer("ZSJN", TimeSpan.FromSeconds(75), TimeSpan.FromSeconds(105), gate);
        var frame = Frame(T, Estimate("A", "E", "17L", 60, T));
        var open = Open("17L", T);
        Assert.Equal(ArrivalStatus.RunwayUnavailable, planner.Evaluate(frame, T).Status);
        Assert.True(gate.Publish(open, T));
        Assert.Single(planner.Evaluate(frame, T).Slots);
        var at = T.AddSeconds(1);
        Assert.True(gate.Publish(new(open.Context with { RunwayOccupied = true }, at, at, false), at));
        Assert.Empty(planner.Evaluate(frame, at).Slots);
        gate.Withdraw("ZSJN", "17L", at);
        Assert.Equal(ArrivalStatus.RunwayUnavailable, planner.Evaluate(frame, at).Status);
    }

    [Fact]
    public void InvalidIntervalsAndOverflowAreRejectedInsteadOfWrapping()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ApproachSequencer("ZSJN", TimeSpan.Zero, TimeSpan.FromSeconds(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ApproachSequencer("ZSJN", TimeSpan.FromSeconds(1), TimeSpan.Zero));
        var a = Estimate("A", "E", "17L", 60, T) with { ThresholdEtaUtc = DateTimeOffset.MaxValue };
        var b = a with { Track = a.Track with { TrackId = "B" } };
        Assert.Equal(ArrivalStatus.InvalidEstimate, Planner.Evaluate(Frame(T, a, b), T).Status);
    }
}
