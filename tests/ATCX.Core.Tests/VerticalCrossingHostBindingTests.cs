using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class VerticalCrossingHostBindingTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 14, 10, 0, TimeSpan.Zero);
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");

    private sealed class Source(Func<VerticalSimulationFrame, VerticalSimulationEvidence?> callback)
        : IVerticalSimulationSource
    {
        public VerticalSimulationEvidence? Observe(VerticalSimulationFrame frame) => callback(frame);
    }

    [Fact]
    public void SameAiracNewHostFrameDoesNotAuthorizeCachedCrossingAfterRouteRevisionChange()
    {
        var engine = new FlightContinuityEngine(Flight)
        {
            Navigation = new NavigationEvidence(Flight.Origin, Flight.Destination, "2601", "2601")
        };
        for (var phase = FlightPhase.Pushback; phase <= FlightPhase.Descent; ++phase)
            engine.Report(phase, Start, Language.InternationalEnglish);
        var host = new FlightAutomation(engine, resumedAt: Start);
        ProcedureConstraintResult? cached = null;
        ProcedureCrossingObservation? cachedObservation = null;
        var at = Start.AddSeconds(1);
        engine.Inputs.Publish(FlightSource.Simulator, new(at, false, 1800, -400, 270), at);
        var fresh = host.EvaluateVertical(at, new Source(frame =>
        {
            var constraints = SyntheticProcedureConstraints.Evaluate(frame, ProcedureKind.Star, "MIN:2000FT", "MAX:210KT");
            cached = constraints.Result;
            cachedObservation = constraints.Observation;
            return new(frame, frame.EvaluatedAt, NavigationRouteVerified: true, IndicatedSpeedKnots: 250,
                Constraints: cached, Crossing: constraints.Observation);
        }));
        Assert.True(fresh.TrustedInputs);
        Assert.True(fresh.Compliance.Alerts.HasFlag(VerticalComplianceAlert.AltitudeViolation));
        Assert.True(fresh.Compliance.Alerts.HasFlag(VerticalComplianceAlert.SpeedViolation));

        // Even the very same timestamp and ownship sample do not make an old pair
        // valid in a newly issued host frame.
        var restamped = host.EvaluateVertical(at, new Source(frame => new(frame, frame.EvaluatedAt,
            NavigationRouteVerified: true, IndicatedSpeedKnots: 250, Constraints: cached,
            Crossing: cachedObservation)));
        Assert.False(restamped.TrustedInputs);
        Assert.True(restamped.Compliance.Alerts.HasFlag(VerticalComplianceAlert.ConstraintsUnavailable));
        Assert.Null(restamped.Tod);

        var tornRoute = host.EvaluateVertical(at, new Source(frame =>
        {
            var newPair = SyntheticProcedureConstraints.Evaluate(frame, ProcedureKind.Star, "MIN:2000FT", "MAX:210KT");
            return new(frame, frame.EvaluatedAt, NavigationRouteVerified: true, IndicatedSpeedKnots: 250,
                Constraints: newPair.Result, Crossing: newPair.Observation,
                TodRoute: new("A320", "different-tod-revision", "ZSJN", "2601", 1500, 0, 0));
        }));
        Assert.False(tornRoute.TrustedInputs);
        Assert.True(tornRoute.Compliance.Alerts.HasFlag(VerticalComplianceAlert.ConstraintsUnavailable));
        Assert.Null(tornRoute.Tod);

        at = at.AddSeconds(1);
        engine.Inputs.Publish(FlightSource.Simulator, new(at, false, 1800, -400, 270), at);
        var stale = host.EvaluateVertical(at, new Source(frame =>
        {
            var current = SyntheticProcedureConstraints.Evaluate(frame, ProcedureKind.Star, "MIN:2000FT", "MAX:210KT");
            return new(frame, frame.EvaluatedAt, NavigationRouteVerified: true, IndicatedSpeedKnots: 250,
                Constraints: cached, Crossing: current.Observation with { RouteRevision = "synthetic-2" });
        }));
        Assert.False(stale.TrustedInputs);
        Assert.True(stale.Compliance.Alerts.HasFlag(VerticalComplianceAlert.ConstraintsUnavailable));
        Assert.False(stale.Compliance.Alerts.HasFlag(VerticalComplianceAlert.AltitudeViolation));
        Assert.False(stale.Compliance.Alerts.HasFlag(VerticalComplianceAlert.SpeedViolation));
        Assert.Null(host.Clearances.Current);
        Assert.False(stale.IsClearance);
    }
}
