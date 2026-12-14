using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class ClearanceSessionTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private static readonly OperationalContext Origin = new("ZBAD", "01L", true, false, true, true, true,
        AuthorityMode.AuthorizedSimulation);
    private static readonly ClearanceInstruction Route = new(ClearanceKind.Route, "TRAIN1");

    private sealed class Scenario
    {
        public ControllerPosition Owner;
        public bool Pending;
        public long Revision;
        public bool Reviewed = true;
        public readonly FlightContinuityEngine Engine = new(new("ZBAD", "ZSJN", "CCA1234", "A320"))
        {
            Navigation = new("ZBAD", "ZSJN", "2001", "2001")
        };
        public readonly ClearanceSession Session;

        public Scenario(ControllerPosition owner = ControllerPosition.Clearance, FlightPhase phase = FlightPhase.AtStand)
        {
            Owner = owner;
            for (var step = 1; step <= (int)phase; step++)
                Engine.Report((FlightPhase)step, Start, Language.InternationalEnglish);
            Frame(Start);
            Session = new(Engine, () => Owner, () => Pending, () => Revision,
                i => Reviewed && i.Route is "TRAIN1" or "AP01" or "P1" or "A1");
        }

        public void Frame(DateTimeOffset at, bool? ground = null) =>
            Engine.Inputs.Publish(FlightSource.Simulator, new(at,
                ground ?? (Engine.Phase <= FlightPhase.Takeoff || Engine.Phase >= FlightPhase.Landing),
                12000, 0, 0), at);
    }

    [Theory]
    [InlineData(ControllerPosition.Clearance, FlightPhase.AtStand, ClearanceKind.Route, "TRAIN1", null)]
    [InlineData(ControllerPosition.Ground, FlightPhase.AtStand, ClearanceKind.Pushback, "P1", null)]
    [InlineData(ControllerPosition.Ground, FlightPhase.Pushback, ClearanceKind.Taxi, "A1", null)]
    [InlineData(ControllerPosition.Ground, FlightPhase.TaxiIn, ClearanceKind.Taxi, "A1", null)]
    [InlineData(ControllerPosition.Tower, FlightPhase.TaxiOut, ClearanceKind.HoldPosition, null, null)]
    [InlineData(ControllerPosition.Departure, FlightPhase.Climb, ClearanceKind.Climb, null, 18000)]
    [InlineData(ControllerPosition.Center, FlightPhase.Cruise, ClearanceKind.Maintain, null, 12000)]
    [InlineData(ControllerPosition.Center, FlightPhase.Cruise, ClearanceKind.Descend, null, 6000)]
    [InlineData(ControllerPosition.Approach, FlightPhase.Descent, ClearanceKind.Approach, "AP01", null)]
    public void EachSeatRequiresExactReadbackBeforeOneShotConsumption(ControllerPosition owner, FlightPhase phase,
        ClearanceKind kind, string? route, int? altitude)
    {
        var scenario = new Scenario(owner, phase);
        var session = scenario.Session;
        var context = phase is FlightPhase.Descent or FlightPhase.TaxiIn ? Origin with { AirportIcao = "ZSJN" } : Origin;
        var instruction = new ClearanceInstruction(kind, route, altitude);
        Assert.True(session.TryIssue(1, instruction, context, Start));
        Assert.True(session.BlocksHandoff);
        Assert.Equal(ClearanceStatus.AwaitingReadback, session.Current!.Status);
        Assert.Equal(owner, session.Current.Owner);
        Assert.False(session.Current.IsOperationalClearance);
        Assert.False(session.TryComplete(1, context, Start));
        Assert.False(session.TryIssue(2, instruction, context, Start));
        Assert.False(session.TryReadback(1, "CCA123", instruction, context, Start));
        Assert.False(session.TryReadback(1, "CCA1234", instruction with { Runway = "19" }, context, Start));
        Assert.Equal(ClearanceFailure.WrongReadback, session.Failure);
        Assert.True(session.TryReadback(1, "cca1234", instruction, context, Start));
        Assert.Equal(ClearanceStatus.Active, session.Current.Status);
        Assert.False(session.TryReadback(1, "CCA1234", instruction, context, Start));
        Assert.True(session.BlocksHandoff);
        var at = Start;
        if (altitude is { } target)
        {
            Assert.False(session.TryComplete(1, context, at));
            at = at.AddSeconds(1);
            scenario.Engine.Inputs.Publish(FlightSource.Simulator, new(at, false, target, 0, 250), at);
        }
        if (kind == ClearanceKind.Maintain)
        {
            Assert.False(session.TryComplete(1, context, at));
            Assert.True(session.TryCancel(1, at));
            Assert.Equal(ClearanceStatus.Cancelled, session.Current.Status);
        }
        else
        {
            Assert.True(session.TryComplete(1, context, at));
            Assert.Equal(ClearanceStatus.Completed, session.Current.Status);
        }
        Assert.False(session.BlocksHandoff);
        Assert.False(session.TryComplete(1, context, at));
        Assert.False(session.TryIssue(1, instruction, context, at));
        Assert.Equal(phase, scenario.Engine.Phase);
    }

    [Fact]
    public void LanguageOrRecognizedRequestsAreNotAuthorityAndCannotBecomeAReadback()
    {
        var scenario = new Scenario();
        var dialogue = new FlightDialogue(scenario.Engine);
        Assert.False(dialogue.Receive("请求推出", Language.ChineseMandarin, Start).IsOperationalClearance);
        Assert.Null(scenario.Session.Current);
        Assert.True(scenario.Session.TryIssue(1, Route, Origin, Start));
        Assert.False(dialogue.Receive("roger", Language.InternationalEnglish, Start).IsOperationalClearance);
        Assert.Equal(ClearanceStatus.AwaitingReadback, scenario.Session.Current!.Status);
    }

    [Fact]
    public void MissingAuthorityWrongAirportAndInconsistentOrAbsentDataNeverAuthorize()
    {
        var scenario = new Scenario();
        var session = scenario.Session;
        foreach (var context in new OperationalContext?[]
        {
            null, Origin with { Authority = AuthorityMode.OnlineReadOnly },
            Origin with { Authority = AuthorityMode.SimulationOnly }, Origin with { WeatherCurrent = false },
            Origin with { TrafficPictureFresh = false }, Origin with { RunwayStatusVerified = false },
            Origin with { AirportIcao = "ZSJN" }
        })
            Assert.False(session.TryIssue(1, Route, context, Start));
        scenario.Engine.Inputs.Publish(FlightSource.AircraftAdapter, new(Start, false, 12000, 0, 100), Start);
        Assert.False(session.TryIssue(1, Route, Origin, Start));
        scenario.Engine.Inputs.Publish(FlightSource.AircraftAdapter, null, Start);
        scenario.Frame(Start, false);
        Assert.False(session.TryIssue(1, Route, Origin, Start));
        Assert.False(session.TryIssue(1, Route, Origin, Start.AddSeconds(6)));
        Assert.Null(session.Current);
    }

    [Fact]
    public void NoImplicitRouteApprovalFromCycleLabelsOrUnverifiedProgramText()
    {
        var scenario = new Scenario();
        var missing = new ClearanceSession(scenario.Engine, () => scenario.Owner, () => false, () => 0);
        Assert.False(missing.TryIssue(1, Route, Origin, Start));
        var session = scenario.Session;
        foreach (var instruction in new[] { new ClearanceInstruction((ClearanceKind)999), Route with { Route = null },
            Route with { Route = "A1\nGO" }, Route with { Route = "UNREGISTERED" }, Route with { AltitudeFeet = 6000 } })
            Assert.False(session.TryIssue(1, instruction, Origin, Start));
        scenario.Engine.Navigation = new("ZBAD", "ZSJN", "2001", "2610");
        Assert.False(session.TryIssue(1, Route, Origin, Start));
        scenario.Engine.Navigation = new();
        Assert.False(session.TryIssue(1, Route, Origin, Start));
        scenario.Engine.Navigation = new("ZBAD", "ZSJN", "2001", "2001");
        Assert.True(session.TryIssue(1, Route, Origin, Start));
        scenario.Engine.Navigation = new("ZBAD", "ZSJN", "2610", "2610");
        Assert.False(session.TryReadback(1, "CCA1234", Route, Origin, Start));
        Assert.Equal(ClearanceStatus.Interrupted, session.Current!.Status);
    }

    [Fact]
    public void GateIsRecheckedAtBothReadbackAndConsumption()
    {
        var scenario = new Scenario();
        var session = scenario.Session;
        Assert.True(session.TryIssue(1, Route, Origin, Start));
        scenario.Reviewed = false;
        Assert.False(session.TryReadback(1, "CCA1234", Route, Origin, Start));
        Assert.Equal(ClearanceStatus.Interrupted, session.Current!.Status);
        scenario.Reviewed = true;
        Assert.True(session.TryIssue(2, Route, Origin, Start));
        Assert.True(session.TryReadback(2, "CCA1234", Route, Origin, Start));
        Assert.False(session.TryComplete(2, Origin with { TrafficPictureFresh = false }, Start));
        Assert.Equal(ClearanceStatus.Interrupted, session.Current.Status);
        Assert.False(session.TryComplete(2, Origin, Start));
    }

    [Fact]
    public void SilentAdapterRebindRequiresANewInstructionEvenWithTheSamePosition()
    {
        var scenario = new Scenario();
        var session = scenario.Session;
        var inputs = scenario.Engine.Inputs;
        inputs.Publish(FlightSource.Simulator, null, Start);
        var sample = new FlightSample(Start, true, 0, 0, 0);
        inputs.Publish(FlightSource.AircraftAdapter, sample, Start);
        Assert.True(session.TryIssue(1, Route, Origin, Start));
        inputs.Publish(FlightSource.AircraftAdapter, null, Start);
        inputs.Publish(FlightSource.AircraftAdapter, sample, Start);
        Assert.False(session.TryReadback(1, "CCA1234", Route, Origin, Start));
        Assert.Equal(ClearanceStatus.Interrupted, session.Current!.Status);
        Assert.True(session.TryIssue(2, Route, Origin, Start));
        inputs.Publish(FlightSource.Simulator, sample, Start);
        session.Refresh(Start);
        Assert.Equal(ClearanceStatus.Interrupted, session.Current.Status);
    }

    [Fact]
    public void SilentFlightTickRejectsBackdatedAuthorityAndLinkEventsButAllowsTheCurrentTime()
    {
        var scenario = new Scenario();
        var flight = scenario.Engine;
        var session = scenario.Session;
        const Language en = Language.InternationalEnglish;
        Assert.NotNull(flight.Tick(Start, en));
        Assert.Null(flight.Tick(Start.AddSeconds(1), en));
        Assert.False(session.TryIssue(1, Route, Origin, Start));
        Assert.Equal(ClearanceFailure.OutOfOrder, session.Failure);
        Assert.True(session.TryIssue(1, Route, Origin, Start.AddSeconds(1)));
        Assert.Null(flight.Tick(Start.AddSeconds(2), en));
        var late = Start.AddSeconds(1);
        session.SetConnected(false, late);
        Assert.True(session.Connected);
        Assert.False(session.TryReject(1, "CCA1234", late));
        Assert.False(session.TryCancel(1, late));
        Assert.False(session.TryRequestRepeat(1, "CCA1234", late));
        Assert.False(session.TryReadback(1, "CCA1234", Route, Origin, late));
        Assert.Equal(ClearanceStatus.AwaitingReadback, session.Current!.Status);
        Assert.True(session.TryReadback(1, "CCA1234", Route, Origin, Start.AddSeconds(2)));
        Assert.Null(flight.Tick(Start.AddSeconds(3), en));
        Assert.False(session.TryComplete(1, Origin, Start.AddSeconds(2)));
        Assert.True(session.TryComplete(1, Origin, Start.AddSeconds(3)));
    }

    [Fact]
    public void ATransferOrOwnerRevisionInvalidatesTheOpenInstruction()
    {
        var scenario = new Scenario { Pending = true };
        var session = scenario.Session;
        Assert.False(session.TryIssue(1, Route, Origin, Start));
        scenario.Pending = false;
        scenario.Owner = ControllerPosition.Ground;
        Assert.False(session.TryIssue(1, Route, Origin, Start));
        scenario.Owner = ControllerPosition.Clearance;
        Assert.True(session.TryIssue(1, Route, Origin, Start));
        scenario.Revision++;
        Assert.False(session.TryReadback(1, "CCA1234", Route, Origin, Start));
        Assert.False(session.BlocksHandoff);
        Assert.True(session.TryIssue(2, Route, Origin, Start));
        scenario.Pending = true;
        session.Refresh(Start);
        Assert.Equal(ClearanceStatus.Interrupted, session.Current!.Status);
        Assert.False(session.BlocksHandoff);
    }

    [Fact]
    public void CancelReplaceRejectsOldEventsAndExpiresEvenWithoutRadioInput()
    {
        var scenario = new Scenario();
        var session = scenario.Session;
        Assert.True(session.TryIssue(1, Route, Origin, Start));
        Assert.False(session.TryCancel(1, Start.AddSeconds(-1)));
        Assert.True(session.TryCancel(1, Start));
        Assert.False(session.TryCancel(1, Start));
        Assert.True(session.TryIssue(2, Route, Origin, Start));
        Assert.False(session.TryReadback(1, "CCA1234", Route, Origin, Start.AddHours(1)));
        Assert.True(session.TryReadback(2, "CCA1234", Route, Origin, Start));
        session.Refresh(Start.AddSeconds(120));
        Assert.Equal(ClearanceStatus.Expired, session.Current!.Status);
        Assert.False(session.BlocksHandoff);
        Assert.False(session.TryIssue(3, Route, Origin, Start));
    }

    [Theory]
    [InlineData(ClearanceKind.Cross, FlightPhase.TaxiOut)]
    [InlineData(ClearanceKind.Takeoff, FlightPhase.TaxiOut)]
    [InlineData(ClearanceKind.Land, FlightPhase.Final)]
    public void NoGenericRunwayBypass(ClearanceKind kind, FlightPhase phase)
    {
        var session = new Scenario(ControllerPosition.Tower, phase).Session;
        var context = phase == FlightPhase.Final ? Origin with { AirportIcao = "ZSJN" } : Origin;
        Assert.False(session.TryIssue(1, new(kind, Runway: "01L"), context, Start));
        Assert.Equal(ClearanceFailure.RunwayNotReserved, session.Failure);
        Assert.Null(session.Current);
    }

    [Theory]
    [InlineData(ClearanceKind.Descend, 18000)]
    [InlineData(ClearanceKind.Climb, 6000)]
    [InlineData(ClearanceKind.Maintain, -1)]
    [InlineData(ClearanceKind.Maintain, 60001)]
    [InlineData(ClearanceKind.Maintain, null)]
    public void InvalidAltitudeOrDirectionCannotBeIssued(ClearanceKind kind, int? altitude)
    {
        var session = new Scenario(ControllerPosition.Center, FlightPhase.Cruise).Session;
        Assert.False(session.TryIssue(1, new(kind, AltitudeFeet: altitude), Origin, Start));
    }
}
