using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class RunwayRecoveryTests
{
    private const Language En = Language.InternationalEnglish;
    private static readonly OperationalContext Clear =
        new("ZBAD", "17L", true, false, true, true, true, AuthorityMode.AuthorizedSimulation);
    private static DateTimeOffset At(int seconds) => DateTimeOffset.UnixEpoch.AddDays(1).AddSeconds(seconds);

    private readonly RunwaySafetyGate gate = new();
    private readonly RunwayActor actor = new(Guid.NewGuid(), Guid.NewGuid());
    private readonly ExitProvider provider = new();

    private sealed class ExitProvider : IRunwayExitProvider
    {
        public Func<RunwayRecoveryRequest, RunwayExitEvidence?> Read { get; set; } = _ => null;
        public RunwayExitEvidence? ObserveExit(RunwayRecoveryRequest request) => Read(request);
    }

    private sealed class CombinedController : ISimulationController, IRunwayExitProvider
    {
        public RunwayExitEvidence? ObserveExit(RunwayRecoveryRequest request) => null;
        public SimulationInput? Poll(SimulationFrame frame) => null;
        public bool VerifyReference(FlightIdentity flight, NavigationEvidence navigation,
            ClearanceInstruction instruction) => false;
    }

    [Fact]
    public void AControllerCannotAlsoBeItsOwnIndependentExitWitness()
    {
        var session = Open(0).Clearances;
        Assert.False(session.BindRunwayRecovery(new CombinedController(), actor, At(0)));
        Assert.True(session.BindRunwayRecovery(provider, actor, At(0)));
        Assert.False(session.BindRunwayRecovery(new ExitProvider(), actor, At(0)));
    }

    private FlightAutomation Open(int second, RunwayActor? bind = null, string callsign = "CCA1234",
        ExitProvider? source = null)
    {
        var now = At(second);
        var session = new FlightContinuityEngine(new("ZBAD", "ZSJN", callsign, "A320"));
        session.Report(FlightPhase.Pushback, now, En);
        session.Report(FlightPhase.TaxiOut, now, En);
        new FlightDialogue(session).Receive("at holding point", En, now);
        session.Inputs.Publish(FlightSource.Simulator, new(now, true, 50, 0, 0), now);
        var sim = new FlightAutomation(session, runway: gate, resumedAt: now);
        Assert.Equal(ControllerPosition.Tower, sim.Handoffs.Owner);
        if (bind != null) Assert.True(sim.Clearances.BindRunwayRecovery(source ?? provider, bind, now));
        return sim;
    }

    private static void Crossing(FlightAutomation sim, int second,
        FlightMilestoneKind kind = FlightMilestoneKind.CrossingStarted, string runway = "17L")
    {
        var now = At(second);
        sim.Session.Inputs.Publish(FlightSource.Simulator, new(now, true, 50, 0, 10), now);
        sim.Observe(new(sim.Session.Flight, second, sim.Session.Inputs.Observe(now), kind, "ZBAD", runway), now, En);
    }

    private bool PublishClear(int second) =>
        gate.Publish(new(Clear, At(second), At(second), false), At(second));

    private bool Reserve(FlightAutomation sim, int second) =>
        sim.Clearances.TryIssueRunway(1, ClearanceKind.Cross, "17L", gate, At(second));

    private FlightAutomation Abandon(int start = 0, bool bound = true)
    {
        var sim = Open(start, bound ? actor : null);
        Assert.True(PublishClear(start));
        Assert.True(Reserve(sim, start));
        Assert.True(sim.Clearances.TryReadback(1, "CCA1234", sim.Clearances.Current!.Instruction, Clear, At(start)));
        Crossing(sim, start + 1);
        Assert.Equal(ClearanceStatus.Executing, sim.Clearances.Current.Status);
        sim.Clearances.RetireRunwaySession(At(start + 2));
        Assert.True(sim.Clearances.RunwayRecoveryPending);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", At(start + 2)));
        return sim;
    }

    [Fact]
    public void ReopeningRequiresIndependentExitThenAnotherFreshVacancyBeforeReallocation()
    {
        var old = Abandon();
        var next = Open(3, actor);
        Assert.True(next.Clearances.RunwayRecoveryPending);
        Crossing(old, 4, FlightMilestoneKind.CrossingCompleted); // callback from disposed session
        Assert.True(PublishClear(4));
        Assert.False(Reserve(Open(4, callsign: "CCA5678"), 4));
        Assert.False(next.Clearances.TryRecoverRunway(At(4))); // provider has no physical exit
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "35R", At(4)));

        var observation = Guid.NewGuid();
        RunwayRecoveryRequest? target = null;
        provider.Read = request => new(target = request, observation, At(5));
        Assert.True(next.Clearances.TryRecoverRunway(At(5)));
        Assert.NotNull(target);
        Assert.NotEqual(Guid.Empty, target.OccupationId);
        Assert.NotEqual(target.OriginSessionId, target.TargetSessionId);
        Assert.Equal((actor, "ZBAD", "17L", At(1), At(2)),
            (target.Actor, target.Airport, target.Runway, target.OccupiedAt, target.RetiredAt));
        var audit = Assert.Single(gate.RecoveryAudit, entry => entry.Recovered);
        Assert.Equal(target.OccupationId, audit.OccupationId);
        Assert.Equal(target.TargetSessionId, audit.SessionId);
        Assert.Equal(observation, audit.ObservationId);
        Assert.False(next.Clearances.RunwayRecoveryPending);
        Assert.False(next.Clearances.TryRecoverRunway(At(5)));
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect("ZBAD", "17L", At(5)));
        Assert.False(PublishClear(5));
        Assert.False(Reserve(Open(5, callsign: "CCA5678"), 5));
        Assert.True(PublishClear(6));
        Assert.True(Reserve(Open(6, callsign: "CCA5678"), 6));
    }

    [Fact]
    public void TimeoutWithdrawAndClearPicturesCannotAdoptAnUnboundOccupation()
    {
        Abandon(bound: false);
        gate.Withdraw("ZBAD", "35R", At(3));
        var next = Open(3600, actor);
        provider.Read = request => new(request, Guid.NewGuid(), At(3601));
        Assert.True(PublishClear(3601));
        Assert.False(next.Clearances.TryRecoverRunway(At(3601)));
        Assert.True(next.Clearances.RunwayRecoveryPending);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", At(3601)));
        Assert.False(Reserve(next, 3601));
    }

    [Fact]
    public void AnActorCannotBeAssignedAfterPhysicalEntryOrOverrideALiveOccupation()
    {
        var sim = Open(0);
        Assert.False(sim.Clearances.BindRunwayRecovery(provider, actor with { ScenarioId = Guid.Empty }, At(0)));
        Assert.False(sim.Clearances.BindRunwayRecovery(provider, actor with { AircraftId = Guid.Empty }, At(0)));
        Crossing(sim, 1);
        Assert.False(sim.Clearances.BindRunwayRecovery(provider, actor, At(2)));
        var concurrent = Open(3, actor);
        provider.Read = request => new(request, Guid.NewGuid(), At(4));
        Assert.False(concurrent.Clearances.TryRecoverRunway(At(4)));
        Assert.False(concurrent.Clearances.RunwayRecoveryPending);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", At(4)));
    }

    [Fact]
    public void AnAlreadyRunningSessionIsNotTheSuccessorOfALaterRetirement()
    {
        var concurrent = Open(0, actor);
        Abandon();
        provider.Read = request => new(request, Guid.NewGuid(), At(3));
        Assert.False(concurrent.Clearances.TryRecoverRunway(At(3)));
        Assert.True(concurrent.Clearances.RunwayRecoveryPending);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", At(3)));
    }

    [Theory]
    [InlineData("retire")]
    [InlineData("replace")]
    [InlineData("withdraw")]
    [InlineData("same-tick")]
    public void AnExitInFlightIsRecheckedAfterTheProviderReturns(string interruption)
    {
        Abandon();
        var next = Open(3, actor);
        provider.Read = request =>
        {
            switch (interruption)
            {
                case "retire": next.Clearances.RetireRunwaySession(At(5)); break;
                case "replace": Open(5, actor); break;
                case "withdraw": gate.Withdraw("ZBAD", "17L", At(5)); break;
                case "same-tick": gate.Withdraw("ZBAD", "17L", At(4)); break;
            }
            return new(request, Guid.NewGuid(), At(4));
        };
        Assert.False(next.Clearances.TryRecoverRunway(At(5)));
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", At(5)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ABackdatedBindingCannotReplaceANewerSessionEvent(bool retired)
    {
        Abandon();
        var current = Open(3, actor);
        if (retired) current.Clearances.RetireRunwaySession(At(10));
        else Assert.False(current.Clearances.TryRecoverRunway(At(10)));

        var delayed = Open(4, actor);
        provider.Read = request => new(request, Guid.NewGuid(), At(5));
        Assert.False(delayed.Clearances.TryRecoverRunway(At(5)));
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", At(10)));
        var latest = Open(11, actor);
        provider.Read = request => new(request, Guid.NewGuid(), At(12));
        Assert.True(latest.Clearances.TryRecoverRunway(At(12)));
    }

    [Theory]
    [InlineData("provider")]
    [InlineData("scenario")]
    [InlineData("aircraft")]
    [InlineData("flight")]
    public void ReusingACallsignOrProviderAloneCannotTakeOverAFlight(string mismatch)
    {
        Abandon();
        var source = mismatch == "provider" ? new ExitProvider() : provider;
        var identity = mismatch switch
        {
            "scenario" => actor with { ScenarioId = Guid.NewGuid() },
            "aircraft" => actor with { AircraftId = Guid.NewGuid() },
            _ => actor
        };
        var next = Open(3, identity, mismatch == "flight" ? "CCA5678" : "CCA1234", source);
        source.Read = request => new(request, Guid.NewGuid(), At(4));
        Assert.False(next.Clearances.TryRecoverRunway(At(4)));
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", At(4)));
    }

    [Theory]
    [InlineData("occupation")]
    [InlineData("actor")]
    [InlineData("origin")]
    [InlineData("target")]
    [InlineData("airport")]
    [InlineData("runway")]
    [InlineData("empty-observation")]
    [InlineData("retirement")]
    [InlineData("binding")]
    [InlineData("delayed")]
    [InlineData("stale")]
    [InlineData("future")]
    [InlineData("offline")]
    public void InvalidOrUnavailableEvidenceIsRejectedAndAudited(string reason)
    {
        Abandon();
        var next = Open(3, actor);
        var now = reason == "stale" ? 11 : 5;
        if (reason == "delayed") Assert.True(PublishClear(5));
        provider.Read = request =>
        {
            var exit = new RunwayExitEvidence(request, Guid.NewGuid(), At(4));
            return reason switch
            {
                "occupation" => exit with { Request = request with { OccupationId = Guid.NewGuid() } },
                "actor" => exit with { Request = request with { Actor = actor with { ScenarioId = Guid.NewGuid() } } },
                "origin" => exit with { Request = request with { OriginSessionId = Guid.NewGuid() } },
                "target" => exit with { Request = request with { TargetSessionId = Guid.NewGuid() } },
                "airport" => exit with { Request = request with { Airport = "ZSJN" } },
                "runway" => exit with { Request = request with { Runway = "17R" } },
                "empty-observation" => exit with { ObservationId = Guid.Empty },
                "retirement" => exit with { ObservedAt = At(2) },
                "binding" => exit with { ObservedAt = At(3) },
                "future" => exit with { ObservedAt = At(6) },
                "offline" => throw new InvalidOperationException(),
                _ => exit
            };
        };
        Assert.False(next.Clearances.TryRecoverRunway(At(now)));
        Assert.True(next.Clearances.RunwayRecoveryPending);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", At(now)));
        Assert.Contains(gate.RecoveryAudit, entry =>
            !entry.Recovered && entry.At == At(now) && !string.IsNullOrWhiteSpace(entry.Reason));
    }

    [Fact]
    public void AQuarantinedFutureExitCannotBecomeValidByWaiting()
    {
        Abandon();
        var next = Open(3, actor);
        var id = Guid.NewGuid();
        provider.Read = request => new(request, id, At(6));
        Assert.False(next.Clearances.TryRecoverRunway(At(5)));
        Assert.False(next.Clearances.TryRecoverRunway(At(6)));
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", At(6)));
        provider.Read = request => new(request, Guid.NewGuid(), At(7));
        Assert.True(next.Clearances.TryRecoverRunway(At(7)));
    }

    [Fact]
    public void ConsumedObservationCannotBeReusedOnANewOccupationByTheSameAircraft()
    {
        Abandon();
        var first = Open(3, actor);
        var id = Guid.NewGuid();
        provider.Read = request => new(request, id, At(4));
        Assert.True(first.Clearances.TryRecoverRunway(At(4)));
        first.Clearances.RetireRunwaySession(At(5));
        Abandon(6);
        var second = Open(9, actor);
        provider.Read = request => new(request, id, At(10));
        Assert.False(second.Clearances.TryRecoverRunway(At(10)));
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", At(10)));
        provider.Read = request => new(request, Guid.NewGuid(), At(11));
        Assert.True(second.Clearances.TryRecoverRunway(At(11)));
        Assert.Equal(2, gate.RecoveryAudit.Where(entry => entry.Recovered)
            .Select(entry => entry.OccupationId).Distinct().Count());
    }

    [Fact]
    public void RecoveringOneOfTwoOppositeDirectionOccupantsNeverClearsTheOther()
    {
        Abandon();
        var otherActor = actor with { AircraftId = Guid.NewGuid() };
        var other = Open(3, otherActor, "CCA5678");
        Crossing(other, 4, runway: "35R"); // unapproved incursion on the same physical strip
        other.Clearances.RetireRunwaySession(At(5));
        var next = Open(6, actor);
        provider.Read = request => new(request, Guid.NewGuid(), At(7));
        Assert.True(next.Clearances.TryRecoverRunway(At(7)));
        Assert.True(next.Clearances.RunwayRecoveryPending);
        Assert.True(PublishClear(8));
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", At(8)));
        Assert.False(Reserve(Open(8, callsign: "CCA9999"), 8));
        Assert.False(next.Clearances.TryRecoverRunway(At(8)));

        var successor = Open(9, otherActor, "CCA5678");
        provider.Read = request => new(request, Guid.NewGuid(), At(10));
        Assert.True(successor.Clearances.TryRecoverRunway(At(10)));
        Assert.False(successor.Clearances.RunwayRecoveryPending);
        Assert.True(PublishClear(11));
        Assert.True(Reserve(Open(11, callsign: "CCA9999"), 11));
    }
}
