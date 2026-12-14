using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Vertical;
using Xunit;
using static ATCX.Core.Tests.ComplianceFlight;
using static ATCX.Core.Vertical.VerticalComplianceAlert;

namespace ATCX.Core.Tests;

public sealed class VerticalCrossingTests
{
    private static (ProcedureConstraintResult Result, ProcedureCrossingObservation Observation) Crossing(
        ComplianceFlight f, string? altitude = "BETWEEN:9000FT:10000FT",
        string? speed = "BETWEEN:190KT:210KT", string? cycle = "2601", int second = 1)
    {
        var at = Start.AddSeconds(second);
        var nav = f.Flight.Navigation;
        if (nav.AircraftCycle != cycle) nav = nav with { AircraftCycle = cycle };
        var frame = new VerticalSimulationFrame(f.Flight.Flight, f.Flight.Phase, nav, f.Flight.Inputs.Observe(at), at);
        return SyntheticProcedureConstraints.Evaluate(frame, ProcedureKind.Star, altitude, speed);
    }

    private static VerticalComplianceReport Observe(ComplianceFlight f,
        (ProcedureConstraintResult Result, ProcedureCrossingObservation Observation)? limits,
        double? ias = 200, int second = 1) =>
        f.Monitor.Evaluate(f.Session, Start.AddSeconds(second), f.Plan, limits?.Result, ias, limits?.Observation);

    [Theory]
    [InlineData(8999, 210d, AltitudeViolation)]
    [InlineData(9000, 190d, None)]
    [InlineData(10000, 210d, None)]
    [InlineData(10001, 211d, AltitudeViolation | SpeedViolation)]
    [InlineData(9500, 189d, SpeedViolation)]
    [InlineData(9500, null, IndicatedSpeedUnavailable)]
    [InlineData(9500, 0d, IndicatedSpeedUnavailable)]
    [InlineData(9500, double.NaN, IndicatedSpeedUnavailable)]
    [InlineData(9500, double.PositiveInfinity, IndicatedSpeedUnavailable)]
    public void ActualAltitudeAndIasAreIndependentAndNotTargets(double feet, double? ias,
        VerticalComplianceAlert expected)
    {
        var f = new ComplianceFlight(FlightPhase.Descent);
        f.Activate(ClearanceKind.Descend, 7000);
        f.Frame(1, feet, -900);
        var report = Observe(f, Crossing(f), ias);
        Assert.Equal(expected, report.Alerts);
        Assert.False(report.IsClearance);
        Assert.False(report.Plan.IsClearance);
        Assert.Equal(7000, f.Session.GetVerifiedAltitude(Start.AddSeconds(1))!.Instruction.AltitudeFeet);
        if (expected == None)
        {
            Assert.Equal(VerticalAdvisoryStatus.Ready, report.Plan.Status);
            Assert.Equal(feet - 7000, report.Plan.RemainingAltitudeToLoseFeet);
        }
        else
        {
            Assert.Null(report.Plan.EstimatedDescentRateFpm);
            Assert.Contains("报告", report.Message);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ClearanceKind.Maintain)]
    [InlineData(ClearanceKind.Climb)]
    public void APlanOrDifferentInstructionCannotClearDescent(ClearanceKind? kind)
    {
        var f = new ComplianceFlight();
        if (kind.HasValue) f.Activate(kind.Value, kind == ClearanceKind.Climb ? 16000 : 12000);
        f.Frame(1, 11950, -120);
        var report = f.At(1);
        Assert.True(report.Alerts.HasFlag(UnauthorizedDescent));
        Assert.Null(report.Plan.EstimatedDescentRateFpm);
        Assert.Contains("核对", report.Message);
    }

    [Theory]
    [InlineData(7001, -700, None)]
    [InlineData(7000, 0, None)]
    [InlineData(7000, -100, UnauthorizedDescent)]
    [InlineData(6999, 0, BelowClearedAltitude)]
    [InlineData(6999, -500, BelowClearedAltitude | UnauthorizedDescent)]
    public void DescendToDoesNotAuthorizePassingThrough(double feet, double rate,
        VerticalComplianceAlert expected)
    {
        var f = new ComplianceFlight(FlightPhase.Descent);
        f.Activate(ClearanceKind.Descend, 7000);
        f.Frame(1, feet, rate);
        var observed = f.At(1);
        Assert.Equal(expected, observed.Alerts);
        if (feet <= 7000) Assert.Null(observed.Plan.EstimatedDescentRateFpm);
        Assert.Equal(ClearanceStatus.Active, f.Session.Current!.Status);
    }

    [Fact]
    public void LateReadbackCannotRetroactivelyClearAnObservationOrExtendTheWindow()
    {
        var f = new ComplianceFlight(FlightPhase.Descent);
        var descent = new ClearanceInstruction(ClearanceKind.Descend, AltitudeFeet: 7000);
        Assert.True(f.Session.TryIssue(1, descent, f.Context, Start));
        f.Frame(1, 11900, -600);
        Assert.True(f.At(1).Alerts.HasFlag(UnauthorizedDescent));
        Assert.True(f.Session.TryReadback(1, "CCA1234", descent, f.Context, Start.AddSeconds(2)));
        Assert.True(f.At(2).Alerts.HasFlag(UnauthorizedDescent));
        f.Frame(3, 11850, -600);
        Assert.Equal(None, f.At(3).Alerts);
        var expiry = f.Session.Current!.ExpiresAt;
        Assert.False(f.Session.TryReadback(1, "CCA1234", descent, f.Context, Start.AddSeconds(3)));
        Assert.Equal(expiry, f.Session.Current.ExpiresAt);
        f.Frame(122, 10500, -600);
        Assert.True(f.At(122).Alerts.HasFlag(UnauthorizedDescent));
        Assert.False(f.Session.TryIssue(1, descent, f.Context, Start.AddSeconds(122)));
    }

    [Fact]
    public void AmendmentRequiresFreshReadbackAndCancelImmediatelyRemovesTarget()
    {
        var f = new ComplianceFlight(FlightPhase.Descent);
        f.Activate(ClearanceKind.Descend, 7000);
        f.Frame(1, 10900, -700);
        var now = Start.AddSeconds(1);
        var amended = new ClearanceInstruction(ClearanceKind.Descend, AltitudeFeet: 8500);
        Assert.True(f.Session.TryAmendAltitude(1, 2, amended, f.Context, now));
        Assert.True(f.At(1).Alerts.HasFlag(UnauthorizedDescent));
        Assert.False(f.Session.TryReadback(1, "CCA1234", amended, f.Context, now));
        Assert.True(f.Session.TryReadback(2, "CCA1234", amended, f.Context, now));
        Assert.Equal(2400, f.At(1).Plan.RemainingAltitudeToLoseFeet);
        Assert.True(f.Session.TryCancel(2, now));
        Assert.True(f.At(1).Alerts.HasFlag(UnauthorizedDescent));
        Assert.Null(f.At(1).Plan.EstimatedDescentRateFpm);
    }

    [Fact]
    public void CrossingNeverHidesIndependentUnauthorizedMovement()
    {
        var f = new ComplianceFlight(FlightPhase.Descent);
        f.Frame(1, 8000, -500);
        var report = Observe(f, Crossing(f), 220);
        Assert.Equal(NoClearance | UnauthorizedDescent | AltitudeViolation | SpeedViolation, report.Alerts);
        Assert.Null(f.Session.Current);
    }

    [Fact]
    public void UnverifiedCycleAndChangedCycleCannotEnforceOldBoundsAndRecoveryIsImmediate()
    {
        var f = new ComplianceFlight(FlightPhase.Descent);
        f.Activate(ClearanceKind.Descend, 7000);
        f.Frame(1, 11000, -700);
        var limits = Crossing(f);
        var bad = Observe(f, Crossing(f, cycle: "2513"), 220);
        Assert.Equal(ConstraintsUnavailable, bad.Alerts);
        Assert.Null(bad.Plan.EstimatedDescentRateFpm);
        f.Flight.Navigation = f.Flight.Navigation with { }; // same cycle labels on a replacement snapshot
        Assert.Equal(ConstraintsUnavailable, Observe(f, limits, 220).Alerts);
        f.Flight.Navigation = new("ZBAD", "ZSJN", "2602", "2602");
        Assert.Equal(ConstraintsUnavailable, Observe(f, limits, 220).Alerts);
        f.Flight.Navigation = new("ZBAD", "ZSJN", "2601", "2601");
        Assert.Equal(AltitudeViolation | SpeedViolation, Observe(f, Crossing(f), 220).Alerts);
        f.Frame(2, 9800, -700);
        Assert.Equal(None, Observe(f, Crossing(f, second: 2), 200, 2).Alerts);
        Assert.Equal(ConstraintsUnavailable, Observe(f, limits, 200, 2).Alerts);

        // Keep the read-back clearance continuously observed until the original proof expires.
        for (var second = 3; second < 61; second++)
        {
            f.Frame(second, 9800 - 10 * (second - 2), -600);
            Assert.Equal(None, f.At(second).Alerts);
        }
        f.Frame(61, 9210, -600);
        Assert.Equal(Start.AddSeconds(61), limits.Result.ExpiresAt);
        Assert.Equal(ConstraintsUnavailable, Observe(f, limits, 200, 61).Alerts);
        Assert.Equal(None, Observe(f, Crossing(f, second: 61), 200, 61).Alerts);
    }

    [Fact]
    public void NoSpeedRestrictionDoesNotRequireIasAndNoFrameDoesNotFakeAnExceedance()
    {
        var f = new ComplianceFlight(FlightPhase.Descent);
        f.Activate(ClearanceKind.Descend, 7000);
        f.Frame(1, 9500, -700);
        Assert.Equal(None, Observe(f, Crossing(f, speed: null), null).Alerts);
        var missing = Observe(f, Crossing(f), 300, 7);
        Assert.Equal(TelemetryUnavailable | NoClearance | ConstraintsUnavailable, missing.Alerts);
        f.Frame(8, 9500, -700);
        Assert.Equal(NoClearance | UnauthorizedDescent, Observe(f, Crossing(f, second: 8), 200, 8).Alerts);
    }

    [Fact]
    public void ApproachWithoutVerifiedCrossingKeepsCoordinationOpen()
    {
        var f = new ComplianceFlight(FlightPhase.Approach);
        f.Activate(ClearanceKind.Descend, 7000);
        f.Frame(1, 9500, -700);
        var report = Observe(f, null);
        Assert.True(report.Alerts.HasFlag(ConstraintsUnavailable));
        Assert.Null(report.Plan.EstimatedDescentRateFpm);
        Assert.Contains("核对", report.Message);
    }

    [Theory]
    [InlineData(1)] // Second callback for the very same sample and timestamp.
    [InlineData(2)] // Next sample, still inside the original source's validity window.
    public void FreshObservationCannotRevalidateCachedResult(int second)
    {
        var f = new ComplianceFlight(FlightPhase.Descent);
        f.Activate(ClearanceKind.Descend, 7000);
        f.Frame(1, 11000, -700);
        var old = Crossing(f);
        Assert.Equal(AltitudeViolation | SpeedViolation, Observe(f, old, 220).Alerts);
        if (second != 1) f.Frame(second, 11000, -700);
        var current = Crossing(f, altitude: "MIN:9000FT", speed: "MAX:240KT", second: second);
        var stale = Observe(f, (old.Result, current.Observation), 220, second);
        Assert.Equal(ConstraintsUnavailable, stale.Alerts);
        Assert.Null(stale.Plan.EstimatedDescentRateFpm);
        Assert.False(stale.IsClearance);
        Assert.Equal(None, Observe(f, current, 220, second).Alerts);
    }

    [Fact]
    public void BoundResultWithoutObservationCannotTriggerViolationOrAllowAdvice()
    {
        var f = new ComplianceFlight(FlightPhase.Descent);
        f.Activate(ClearanceKind.Descend, 7000);
        f.Frame(1, 11000, -700);
        var bound = Crossing(f);
        var report = f.Monitor.Evaluate(f.Session, Start.AddSeconds(1), f.Plan, bound.Result, 220);
        Assert.Equal(ConstraintsUnavailable, report.Alerts);
        Assert.Null(report.Plan.EstimatedDescentRateFpm);
        Assert.Equal(7000, f.Session.Current!.Instruction.AltitudeFeet);
    }

    [Fact]
    public void ReconnectingWithIdenticalSampleCannotResurrectPriorCrossing()
    {
        var f = new ComplianceFlight(FlightPhase.Descent);
        f.Frame(1, 11000);
        var at = Start.AddSeconds(1);
        var old = Crossing(f);
        var before = old.Observation.Frame.Observation;
        Assert.Equal(NoClearance | AltitudeViolation | SpeedViolation, Observe(f, old, 220).Alerts);

        f.Flight.Inputs.Publish(FlightSource.Simulator, null, at);
        f.Flight.Inputs.Publish(FlightSource.Simulator, before.Sample, at);
        var after = f.Flight.Inputs.Observe(at);
        Assert.Same(before.Sample, after.Sample);
        Assert.NotEqual(before.SourceRevision, after.SourceRevision);
        Assert.Equal(NoClearance | ConstraintsUnavailable, Observe(f, old, 220).Alerts);
        Assert.Equal(NoClearance | AltitudeViolation | SpeedViolation, Observe(f, Crossing(f), 220).Alerts);
        Assert.Null(f.Session.Current);
    }
}
