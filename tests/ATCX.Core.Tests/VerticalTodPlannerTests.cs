using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class VerticalTodPlannerTests
{
    private readonly VerticalTodPlanner _planner = new();

    // Deliberately constant fictitious grid so the expected time and distance are exact.
    private static AircraftVerticalPerformanceProfile Grid(string version = "v1", double descent = 1000) =>
        new("SYNTH", 1000, 2000,
            (from h in new[] { 0, 24000 }
             from w in new[] { 1000, 2000 }
             select new AircraftVerticalPerformancePoint(h, w, 1200, descent)).ToArray(),
            new PerformanceProvenance("synthetic test", "internal-test", version,
                PerformanceUnits.FeetKgKnotsFpm, PerformanceSource.Synthetic));

    private static readonly TodRouteContext Route = new("SYNTH", "route-1", "TEST", "nav-1", 1500, 20, 20);
    private static readonly VerticalPlanInput Telemetry = new("TEST1", VerticalFlightPhase.Cruise,
        21000, 24000, null, 1000, 200, 300, 0, true, true, true, true, false);

    [Fact]
    public void UsesActualAltitudeAndMeasuredGroundSpeedNotClearanceOrFiledLevel()
    {
        var plan = _planner.Recalculate(Grid(), Telemetry, Route);
        Assert.Equal(VerticalAdvisoryStatus.Ready, plan.Status);
        Assert.False(plan.IsClearance);
        Assert.Contains("合成测试", plan.Message);
        Assert.Equal(300, plan.ForecastDescentGroundSpeedKnots);
        Assert.Equal(100, plan.EstimatedTopOfDescentNm);
        Assert.Equal(20, plan.EstimatedMinutesToTod);
        Assert.Equal(plan, _planner.Recalculate(Grid(), Telemetry with
        {
            PlannedCruiseAltitudeFeet = 31000, ClearedAltitudeFeet = 9000, HasControllerClearance = true
        }, Route));
        Assert.Null(Telemetry.ClearedAltitudeFeet);
    }

    [Fact]
    public void RecomputesForRouteAndDestinationIncludingEqualDistanceReroutes()
    {
        var first = _planner.Recalculate(Grid(), Telemetry, Route);
        var reroute = Route with { RouteRevision = "route-2" };
        var sameDistance = _planner.Recalculate(Grid(), Telemetry, reroute);
        Assert.NotEqual(first.Inputs, sameDistance.Inputs);
        Assert.Equal(first.EstimatedMinutesToTod, sameDistance.EstimatedMinutesToTod);
        var shorter = _planner.Recalculate(Grid(), Telemetry with { DistanceToDestinationNm = 150 }, reroute);
        Assert.Equal(10, shorter.EstimatedMinutesToTod);
        var diversion = _planner.Recalculate(Grid(), Telemetry with { DestinationElevationFeet = 3000 },
            reroute with { Destination = "DIVR" });
        Assert.Equal("DIVR", diversion.Inputs.Route!.Destination);
        Assert.Equal(90, diversion.EstimatedTopOfDescentNm);
        Assert.Equal(22, diversion.EstimatedMinutesToTod);
    }

    [Theory]
    [InlineData(20, 80, 300, 21000, 120, 16)]
    [InlineData(20, -40, 300, 21000, 80, 24)]
    [InlineData(-40, 20, 300, 21000, 120, 16)]
    [InlineData(20, 20, 240, 21000, 80, 30)]
    [InlineData(20, 20, 300, 19000, 90, 22)]
    public void RecomputesForCurrentAndForecastWindSpeedAndAltitude(double wind, double forecast, double gs,
        double altitude, double distance, double time)
    {
        var result = _planner.Recalculate(Grid(), Telemetry with
            { GroundSpeedKnots = gs, CurrentAltitudeFeet = altitude },
            Route with { CurrentWindKnots = wind, ForecastWindKnots = forecast });
        Assert.Equal(distance, result.EstimatedTopOfDescentNm);
        Assert.Equal(time, result.EstimatedMinutesToTod);
        Assert.Equal(gs, result.Inputs.GroundSpeedKnots);
        Assert.False(result.IsClearance);
    }

    [Fact]
    public void RecalculatesOnDataRevisionAndRetainsProvenance()
    {
        int verifications = 0;
        var planner = new VerticalTodPlanner(new AircraftVerticalPerformanceModel(_ => { verifications++; return true; }));
        var fixture = Grid() with { Provenance = Grid().Provenance! with { Kind = PerformanceSource.External } };
        var first = planner.Recalculate(fixture, Telemetry, Route);
        var next = planner.Recalculate(fixture, Telemetry, Route with { NavigationVersion = "nav-2" });
        Assert.NotEqual(first.Inputs, next.Inputs);
        Assert.Equal(2, verifications);
        var revised = planner.Recalculate(Grid("v2", 2000), Telemetry, Route);
        Assert.Equal("v2", revised.Inputs.Provenance!.Version);
        Assert.Equal(50, revised.EstimatedTopOfDescentNm);
        Assert.Equal(30, revised.EstimatedMinutesToTod);
    }

    [Theory]
    [InlineData(99, 0)]
    [InlineData(100, 0)]
    [InlineData(100.01, 0.002)]
    public void ZeroOnlyWhenCalculatedAndAtOrPastTod(double distance, double expected)
    {
        var result = _planner.Recalculate(Grid(), Telemetry with
            { Phase = VerticalFlightPhase.Descent, DistanceToDestinationNm = distance }, Route);
        Assert.Equal(expected, result.EstimatedMinutesToTod!.Value, 8);
        Assert.False(result.IsClearance);
    }

    [Fact]
    public void InvalidatedInputsRemoveTodAndRecoveryRecomputes()
    {
        var first = _planner.Recalculate(Grid(), Telemetry, Route);
        Assert.Equal(20, first.EstimatedMinutesToTod);
        foreach (var invalid in new[]
        {
            Telemetry with { PositionFresh = false },
            Telemetry with { NavigationRouteVerified = false },
            Telemetry with { WeatherCurrent = false },
            Telemetry with { DistanceToDestinationNm = double.NaN },
            Telemetry with { DistanceToDestinationNm = null },
            Telemetry with { DistanceToDestinationNm = -1 },
            Telemetry with { DestinationElevationFeet = null },
            Telemetry with { Phase = VerticalFlightPhase.GoAround },
            Telemetry with { Phase = VerticalFlightPhase.OnGround }
        })
            AssertUnavailable(_planner.Recalculate(Grid(), invalid, Route));

        foreach (var invalid in new[]
        {
            Route with { RouteRevision = "" }, Route with { Destination = " " },
            Route with { NavigationVersion = "" }, Route with { ForecastWindKnots = double.NaN },
            Route with { CurrentWindKnots = double.NaN }, Route with { SpeedReference = SpeedReference.TrueAirspeed },
            Route with { ForecastWindKnots = -180, CurrentWindKnots = 180 },
            Route with { AircraftType = "OTHER" }
        })
            AssertUnavailable(_planner.Recalculate(Grid(), Telemetry, invalid));
        AssertUnavailable(_planner.Recalculate(null, Telemetry, Route));
        AssertUnavailable(_planner.Recalculate(Grid(), Telemetry, null));
        Assert.Equal(18, _planner.Recalculate(Grid(), Telemetry with { DistanceToDestinationNm = 190 }, Route)
            .EstimatedMinutesToTod);
    }

    private static void AssertUnavailable(TodPlan plan)
    {
        Assert.NotEqual(VerticalAdvisoryStatus.Ready, plan.Status);
        Assert.False(plan.IsClearance);
        Assert.Null(plan.EstimatedMinutesToTod);
        Assert.Null(plan.EstimatedTopOfDescentNm);
        Assert.Null(plan.ForecastDescentGroundSpeedKnots);
    }
}
