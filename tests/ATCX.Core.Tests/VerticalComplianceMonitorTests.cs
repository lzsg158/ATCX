using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

// All levels, speeds, timings and cycle labels below are synthetic training fixtures.
internal sealed class ComplianceFlight
{
    public static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    public readonly FlightContinuityEngine Flight = new(new("ZBAD", "ZSJN", "CCA1234", "A320"))
        { Navigation = new("ZBAD", "ZSJN", "2601", "2601") };
    public readonly ClearanceSession Session;
    public readonly VerticalComplianceMonitor Monitor = new();
    public readonly OperationalContext Context = new("ZSJN", "09", true, false, true, true, true,
        AuthorityMode.AuthorizedSimulation);
    // Deliberately incorrect phase, speed, altitude and fabricated clearance must be ignored.
    public readonly VerticalPlanInput Plan = new("CCA1234", VerticalFlightPhase.OnGround, 9999, 32000, 1000,
        100, 80, 12, 300, true, true, true, true, true);

    public ComplianceFlight(FlightPhase phase = FlightPhase.Cruise)
    {
        for (var i = 1; i <= (int)phase; i++) Flight.Report((FlightPhase)i, Start, Language.InternationalEnglish);
        Assert.Equal(phase, Flight.Phase);
        Session = new(Flight, () => phase == FlightPhase.Approach ? ControllerPosition.Approach :
            ControllerPosition.Center, () => false, () => 1);
        Frame(0, 12000);
    }

    public void Frame(int second, double feet, double fpm = 0)
    {
        var now = Start.AddSeconds(second);
        Flight.Inputs.Publish(FlightSource.Simulator, new(now, false, feet, fpm, 320), now);
    }

    public void Activate(ClearanceKind kind, int feet, int second = 0, long id = 1)
    {
        var now = Start.AddSeconds(second);
        var clearance = new ClearanceInstruction(kind, AltitudeFeet: feet);
        Assert.True(Session.TryIssue(id, clearance, Context, now));
        Assert.True(Session.TryReadback(id, Flight.Flight.Callsign, clearance, Context, now));
    }

    public VerticalComplianceReport At(int second) => Monitor.Evaluate(Session, Start.AddSeconds(second), Plan);
}

public sealed class VerticalComplianceMonitorTests
{
    [Theory]
    [InlineData(11699, CruiseAltitudeStatus.BelowClearedAltitude, VerticalComplianceAlert.BelowClearedAltitude)]
    [InlineData(11700, CruiseAltitudeStatus.OnTarget, VerticalComplianceAlert.None)]
    [InlineData(12300, CruiseAltitudeStatus.OnTarget, VerticalComplianceAlert.None)]
    [InlineData(12301, CruiseAltitudeStatus.AboveClearedAltitude, VerticalComplianceAlert.AboveClearedAltitude)]
    public void CruiseChecksActualLevelAgainstReadBackMaintainOnly(double feet, CruiseAltitudeStatus status,
        VerticalComplianceAlert alert)
    {
        var f = new ComplianceFlight();
        f.Activate(ClearanceKind.Maintain, 12000);
        f.Frame(1, feet);
        var result = f.At(1);
        Assert.Equal(status, result.Cruise!.Status);
        Assert.Equal(feet - 12000, result.Cruise.DeviationFeet);
        Assert.Equal(alert, result.Alerts);
        Assert.False(result.IsClearance);
        Assert.False(result.Plan.IsClearance);
        Assert.Null(result.Plan.EstimatedDescentRateFpm);
        Assert.Equal(ClearanceStatus.Active, f.Session.Current!.Status);
    }

    [Fact]
    public void UntrustedPlanAndAwaitingReadbackNeverSupplyACruiseTarget()
    {
        var f = new ComplianceFlight();
        var now = ComplianceFlight.Start;
        Assert.True(f.Session.TryIssue(1, new(ClearanceKind.Maintain, AltitudeFeet: 12000), f.Context, now));
        var report = f.At(0);
        Assert.Equal(CruiseAltitudeStatus.HoldCurrentClearance, report.Cruise!.Status);
        Assert.Null(report.Cruise.DeviationFeet);
        Assert.True(report.Alerts.HasFlag(VerticalComplianceAlert.NoClearance));
        Assert.Equal(VerticalAdvisoryStatus.HoldCurrentClearance, report.Plan.Status);
        Assert.Null(report.Plan.EstimatedDescentRateFpm);
        Assert.Null(report.Plan.EstimatedMinutesToTargetAltitude);
    }

    [Fact]
    public void MissingRouteStillObservesCruiseButCannotPlan()
    {
        var f = new ComplianceFlight();
        f.Activate(ClearanceKind.Maintain, 12000);
        f.Flight.Navigation = new();
        f.Frame(1, 12400);
        var report = f.At(1);
        Assert.Equal(CruiseAltitudeStatus.AboveClearedAltitude, report.Cruise!.Status);
        Assert.True(report.Alerts.HasFlag(VerticalComplianceAlert.NavigationUnverified));
        Assert.Equal(VerticalAdvisoryStatus.NeedsData, report.Plan.Status);
        Assert.Null(report.Plan.EstimatedTopOfDescentNm);
    }

    [Fact]
    public void TelemetryLossClearsAuthorityAndRecoveryRequiresNewReadback()
    {
        var f = new ComplianceFlight();
        f.Activate(ClearanceKind.Maintain, 12000);
        Assert.True(f.At(6).Alerts.HasFlag(VerticalComplianceAlert.TelemetryUnavailable));
        f.Frame(7, 12000);
        Assert.Equal(CruiseAltitudeStatus.HoldCurrentClearance, f.At(7).Cruise!.Status);
        f.Activate(ClearanceKind.Maintain, 12000, 7, 2);
        Assert.Equal(CruiseAltitudeStatus.OnTarget, f.At(7).Cruise!.Status);
    }

    [Fact]
    public void WrongCallsignCannotImportAnotherFlightsPlan()
    {
        var f = new ComplianceFlight();
        f.Activate(ClearanceKind.Descend, 7000);
        var report = f.Monitor.Evaluate(f.Session, ComplianceFlight.Start, f.Plan with { Callsign = "OTHER" });
        Assert.Equal(f.Flight.Flight.Callsign, report.Plan.Callsign);
        Assert.Null(report.Plan.EstimatedTopOfDescentNm);
        Assert.True(report.Alerts.HasFlag(VerticalComplianceAlert.NavigationUnverified));
    }
}
