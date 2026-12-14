using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class AircraftVerticalPerformanceModelTests
{
    private static AircraftVerticalPerformanceProfile Profile() => new(
        "A320-TEST",
        50000,
        80000,
        new[]
        {
            new AircraftVerticalPerformancePoint(0, 50000, 2500, 1800),
            new AircraftVerticalPerformancePoint(0, 80000, 1800, 1500),
            new AircraftVerticalPerformancePoint(30000, 50000, 1200, 1600),
            new AircraftVerticalPerformancePoint(30000, 80000, 700, 1300)
        });

    private static AircraftVerticalPerformanceInput Climb() => new(
        "CCA1234", VerticalFlightPhase.Climb, 15000, 30000, 65000,
        300, 0, 1200, 30000, true, true);

    private static AircraftVerticalPerformanceInput Descent() => new(
        "CCA1234", VerticalFlightPhase.Descent, 30000, 9000, 65000,
        400, 30, -1500, 9000, true, true);

    [Fact]
    public void InterpolatesClimbPerformanceByAltitudeAndWeight()
    {
        var result = new AircraftVerticalPerformanceModel().Evaluate(Profile(), Climb());
        Assert.Equal(AircraftPerformanceStatus.Estimated, result.Status);
        Assert.Equal("A320-TEST", result.AircraftType);
        Assert.Equal(1550, result.EstimatedVerticalSpeedFpm);
        Assert.Equal(9.7, result.EstimatedMinutesToTargetAltitude);
        Assert.False(result.IsClearance);
    }

    [Fact]
    public void InterpolatesDescentPerformanceAndAppliesAlongTrackWind()
    {
        var result = new AircraftVerticalPerformanceModel().Evaluate(Profile(), Descent());
        Assert.Equal(AircraftPerformanceStatus.Estimated, result.Status);
        Assert.Equal(1450, result.EstimatedVerticalSpeedFpm);
        Assert.Equal(430, result.AlongTrackGroundSpeedKnots);
        Assert.Equal(103.8, result.EstimatedDescentDistanceNm);
        Assert.False(result.IsClearance);
    }

    [Fact]
    public void MissingProfileDoesNotFallBackToGenericRate()
    {
        var result = new AircraftVerticalPerformanceModel().Evaluate(null, Climb());
        Assert.Equal(AircraftPerformanceStatus.NeedsData, result.Status);
        Assert.Null(result.EstimatedVerticalSpeedFpm);
    }

    [Fact]
    public void RejectsIncompletePerformanceGrid()
    {
        var invalid = Profile() with { Points = Profile().Points.Take(3).ToArray() };
        var result = new AircraftVerticalPerformanceModel().Evaluate(invalid, Climb());
        Assert.Equal(AircraftPerformanceStatus.NeedsData, result.Status);
    }

    [Fact]
    public void RejectsDuplicateGridCoordinates()
    {
        var profile = Profile();
        var invalid = profile with { Points = profile.Points.Concat(new[] { profile.Points[0] }).ToArray() };
        var result = new AircraftVerticalPerformanceModel().Evaluate(invalid, Climb());
        Assert.Equal(AircraftPerformanceStatus.NeedsData, result.Status);
    }

    [Fact]
    public void RejectsWeightOutsideProfileEnvelope()
    {
        var result = new AircraftVerticalPerformanceModel().Evaluate(Profile(), Climb() with { GrossWeightKg = 90000 });
        Assert.Equal(AircraftPerformanceStatus.NeedsData, result.Status);
    }

    [Fact]
    public void StaleTelemetryPreventsEstimate()
    {
        var result = new AircraftVerticalPerformanceModel().Evaluate(Profile(), Climb() with { TelemetryFresh = false });
        Assert.Equal(AircraftPerformanceStatus.NeedsData, result.Status);
    }

    [Fact]
    public void RejectsInvalidWindAndGroundSpeed()
    {
        var model = new AircraftVerticalPerformanceModel();
        Assert.Equal(AircraftPerformanceStatus.NeedsData,
            model.Evaluate(Profile(), Climb() with { AlongTrackWindKnots = double.NaN }).Status);
        Assert.Equal(AircraftPerformanceStatus.NeedsData,
            model.Evaluate(Profile(), Climb() with { GroundSpeedKnots = 0 }).Status);
    }

    [Fact]
    public void ClearanceMustExplicitlyMatchTargetAltitude()
    {
        var result = new AircraftVerticalPerformanceModel().Evaluate(Profile(),
            Climb() with { ClearedAltitudeFeet = 25000 });
        Assert.Equal(AircraftPerformanceStatus.HoldCurrentClearance, result.Status);
        Assert.Null(result.EstimatedMinutesToTargetAltitude);
    }

    [Fact]
    public void NoClearanceMeansNoExecutableVerticalEstimate()
    {
        var result = new AircraftVerticalPerformanceModel().Evaluate(Profile(),
            Climb() with { HasControllerClearance = false });
        Assert.Equal(AircraftPerformanceStatus.HoldCurrentClearance, result.Status);
        Assert.False(result.IsClearance);
    }

    [Fact]
    public void RejectsPhaseAndTargetDirectionMismatch()
    {
        var result = new AircraftVerticalPerformanceModel().Evaluate(Profile(),
            Climb() with { TargetAltitudeFeet = 12000 });
        Assert.Equal(AircraftPerformanceStatus.NotApplicable, result.Status);
    }

    [Fact]
    public void RejectsOutOfRangeVerticalSpeedTelemetry()
    {
        var result = new AircraftVerticalPerformanceModel().Evaluate(Profile(),
            Climb() with { CurrentVerticalSpeedFpm = 9000 });
        Assert.Equal(AircraftPerformanceStatus.NeedsData, result.Status);
    }
}
