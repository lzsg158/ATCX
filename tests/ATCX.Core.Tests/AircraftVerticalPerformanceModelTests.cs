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
        }, new PerformanceProvenance("roadmap test fixture", "internal-test", "test-v1",
            PerformanceUnits.FeetKgKnotsFpm, PerformanceSource.Synthetic));

    private static AircraftVerticalPerformanceInput Climb() => new(
        "CCA1234", VerticalFlightPhase.Climb, 15000, 30000, 65000,
        300, 0, 1200, 30000, true, true, "A320-TEST");

    private static AircraftVerticalPerformanceInput Descent() => new(
        "CCA1234", VerticalFlightPhase.Descent, 30000, 9000, 65000,
        400, 30, -1500, 9000, true, true, "A320-TEST");

    [Fact]
    public void InterpolatesClimbPerformanceByAltitudeAndWeight()
    {
        var result = new AircraftVerticalPerformanceModel().Evaluate(Profile(), Climb());
        Assert.Equal(AircraftPerformanceStatus.Estimated, result.Status);
        Assert.Equal("A320-TEST", result.AircraftType);
        Assert.Equal(1550, result.EstimatedVerticalSpeedFpm);
        Assert.Equal(12.2, result.EstimatedMinutesToTargetAltitude);
        Assert.False(result.IsClearance);
    }

    [Fact]
    public void InterpolatesDescentPerformanceWithoutDoubleCountingWind()
    {
        var result = new AircraftVerticalPerformanceModel().Evaluate(Profile(), Descent());
        Assert.Equal(AircraftPerformanceStatus.Estimated, result.Status);
        Assert.Equal(1450, result.EstimatedVerticalSpeedFpm);
        Assert.Equal(400, result.AlongTrackGroundSpeedKnots);
        Assert.Equal(92.2, result.EstimatedDescentDistanceNm);
        Assert.Null(result.EstimatedMinutesToTod);
        Assert.Equal(Profile().Provenance, result.Provenance);
        Assert.Contains("合成测试", result.Message);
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

    [Fact]
    public void IntegratesAcrossAllRowsIncludingFlatPartialSegment()
    {
        var profile = Profile() with
        {
            Points = (from a in new[] { 0, 15000, 30000 }
                      from w in new[] { 50000, 80000 }
                      select new AircraftVerticalPerformancePoint(a, w, 1200, a == 30000 ? 2000 : 1000)).ToArray()
        };
        var result = new AircraftVerticalPerformanceModel().Evaluate(profile, Descent());
        // 30k -> 15k: 15*ln(2) minutes; 15k -> 9k: 6 minutes.
        Assert.Equal(16.4, result.EstimatedMinutesToTargetAltitude);
        Assert.Equal(109.3, result.EstimatedDescentDistanceNm);
        Assert.Equal(2000, result.EstimatedVerticalSpeedFpm);
        Assert.Null(result.EstimatedMinutesToTod);
    }

    [Fact]
    public void RejectsMissingOrInconsistentSourceRightsVersionUnitsAndCoverage()
    {
        var p = Profile();
        var s = p.Provenance!;
        foreach (var bad in new[]
        {
            p with { Provenance = null },
            p with { Provenance = s with { Source = " " } },
            p with { Provenance = s with { License = "" } },
            p with { Provenance = s with { Version = "" } },
            p with { Provenance = s with { Kind = PerformanceSource.Unknown } },
            p with { Provenance = s with { Units = PerformanceUnits.Unknown } },
            p with { MinimumGrossWeightKg = 49000 },
            p with { MaximumGrossWeightKg = 90000 },
            p with { Points = p.Points.Append(null!).ToArray() }
        })
        {
            var result = new AircraftVerticalPerformanceModel().Evaluate(bad, Climb());
            Assert.Equal(AircraftPerformanceStatus.NeedsData, result.Status);
            Assert.Null(result.EstimatedMinutesToTargetAltitude);
        }
    }

    [Fact]
    public void NoExtrapolationBeyondLastRowEvenIfCurrentPointIsValid()
    {
        var result = new AircraftVerticalPerformanceModel().Evaluate(Profile(),
            Climb() with { TargetAltitudeFeet = 31000, ClearedAltitudeFeet = 31000 });
        Assert.Equal(AircraftPerformanceStatus.NeedsData, result.Status);
        Assert.Null(result.EstimatedVerticalSpeedFpm);
    }

    [Fact]
    public void ExternalMetadataAloneNeverVerifiesPayload()
    {
        var p = Profile() with { Provenance = Profile().Provenance! with { Kind = PerformanceSource.External } };
        Assert.Equal(AircraftPerformanceStatus.NeedsData, new AircraftVerticalPerformanceModel().Evaluate(p, Climb()).Status);
        var offline = new AircraftVerticalPerformanceModel(_ => throw new IOException());
        Assert.Equal(AircraftPerformanceStatus.NeedsData, offline.Evaluate(p, Climb()).Status);

        // A synthetic registry fixture, not production aircraft data.
        var model = new AircraftVerticalPerformanceModel(q => q.Provenance == p.Provenance &&
            q.AircraftType == p.AircraftType && q.Points.SequenceEqual(p.Points));
        Assert.Equal(AircraftPerformanceStatus.Estimated, model.Evaluate(p, Climb()).Status);
        var changed = p with { Points = p.Points.Select(x => x with { ClimbRateFpm = 1111 }).ToArray() };
        Assert.Equal(AircraftPerformanceStatus.NeedsData, model.Evaluate(changed, Climb()).Status);
    }

    [Theory]
    [InlineData(null, SpeedReference.GroundSpeed)]
    [InlineData("B737-TEST", SpeedReference.GroundSpeed)]
    [InlineData("A320-TEST", SpeedReference.Unknown)]
    [InlineData("A320-TEST", SpeedReference.IndicatedAirspeed)]
    [InlineData("A320-TEST", SpeedReference.TrueAirspeed)]
    public void RejectsWrongAircraftAndNonGroundSpeed(string? aircraft, SpeedReference reference)
    {
        var result = new AircraftVerticalPerformanceModel().Evaluate(Profile(),
            Descent() with { AircraftType = aircraft, SpeedReference = reference });
        Assert.Equal(AircraftPerformanceStatus.NeedsData, result.Status);
        Assert.Null(result.EstimatedDescentDistanceNm);
        Assert.False(result.IsClearance);
    }
}
