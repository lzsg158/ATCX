using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class VerticalManagementEngineTests
{
    private static VerticalPlanInput Valid(
        double distanceNm = 120,
        bool hasClearance = true,
        bool trafficFresh = true,
        bool weatherCurrent = true) =>
        new(
            "CCA1234",
            VerticalFlightPhase.Cruise,
            CurrentAltitudeFeet: 35000,
            PlannedCruiseAltitudeFeet: 35000,
            ClearedAltitudeFeet: 6000,
            DestinationElevationFeet: 1000,
            DistanceToDestinationNm: distanceNm,
            GroundSpeedKnots: 450,
            VerticalSpeedFpm: 0,
            PositionFresh: true,
            NavigationRouteVerified: true,
            TrafficPictureFresh: trafficFresh,
            WeatherCurrent: weatherCurrent,
            HasControllerClearance: hasClearance);

    [Fact]
    public void CalculatesThreeToOneTodAsPlanningEstimate()
    {
        var result = new VerticalManagementEngine().Evaluate(Valid());

        Assert.Equal(VerticalAdvisoryStatus.Ready, result.Status);
        Assert.Equal(102, result.EstimatedTopOfDescentNm);
        Assert.Equal(2.4, result.EstimatedMinutesToTod);
        Assert.False(result.IsClearance);
    }

    [Fact]
    public void ReachingTodDoesNotCreateClearance()
    {
        var result = new VerticalManagementEngine().Evaluate(Valid(distanceNm: 80, hasClearance: false));

        Assert.Equal(VerticalAdvisoryStatus.HoldCurrentClearance, result.Status);
        Assert.False(result.IsClearance);
        Assert.Contains("不得自动开始下降", result.Message);
    }

    [Fact]
    public void StaleTrafficOrWeatherPreventsReadyAdvisory()
    {
        var staleTraffic = new VerticalManagementEngine().Evaluate(Valid(trafficFresh: false));
        var staleWeather = new VerticalManagementEngine().Evaluate(Valid(weatherCurrent: false));

        Assert.Equal(VerticalAdvisoryStatus.NeedsData, staleTraffic.Status);
        Assert.Equal(VerticalAdvisoryStatus.NeedsData, staleWeather.Status);
    }

    [Fact]
    public void UnverifiedRouteOrStalePositionPreventsTodCalculation()
    {
        var route = Valid() with { NavigationRouteVerified = false };
        var position = Valid() with { PositionFresh = false };

        Assert.Equal(VerticalAdvisoryStatus.NeedsData, new VerticalManagementEngine().Evaluate(route).Status);
        Assert.Equal(VerticalAdvisoryStatus.NeedsData, new VerticalManagementEngine().Evaluate(position).Status);
    }

    [Theory]
    [InlineData(VerticalFlightPhase.Climb)]
    [InlineData(VerticalFlightPhase.GoAround)]
    [InlineData(VerticalFlightPhase.OnGround)]
    [InlineData(VerticalFlightPhase.Unknown)]
    public void DoesNotGenerateNormalDescentPlanForOtherPhases(VerticalFlightPhase phase)
    {
        var input = Valid() with { Phase = phase };

        Assert.Equal(VerticalAdvisoryStatus.NotApplicable, new VerticalManagementEngine().Evaluate(input).Status);
    }


    [Fact]
    public void ClimbEstimateUsesCurrentRateAndOnlyClearedAltitude()
    {
        var input = Valid() with
        {
            Phase = VerticalFlightPhase.Climb,
            CurrentAltitudeFeet = 12000,
            PlannedCruiseAltitudeFeet = 35000,
            ClearedAltitudeFeet = 18000,
            VerticalSpeedFpm = 1500
        };

        var result = new VerticalManagementEngine().Evaluate(input);

        Assert.Equal(VerticalAdvisoryStatus.Ready, result.Status);
        Assert.Equal(4, result.EstimatedMinutesToTargetAltitude);
        Assert.Equal(6000, result.RemainingAltitudeToTargetFeet);
        Assert.False(result.IsClearance);
    }

    [Fact]
    public void ClimbDoesNotUsePlannedCruiseAltitudeWhenNoClearanceExists()
    {
        var input = Valid() with
        {
            Phase = VerticalFlightPhase.Climb,
            CurrentAltitudeFeet = 12000,
            PlannedCruiseAltitudeFeet = 35000,
            ClearedAltitudeFeet = null,
            VerticalSpeedFpm = 1500
        };

        var result = new VerticalManagementEngine().Evaluate(input);

        Assert.Equal(VerticalAdvisoryStatus.HoldCurrentClearance, result.Status);
        Assert.Null(result.EstimatedMinutesToTargetAltitude);
        Assert.Contains("不得自动爬升", result.Message);
    }

    [Fact]
    public void ClimbWithoutReliablePositiveVerticalSpeedDoesNotEstimateCompletion()
    {
        var input = Valid() with
        {
            Phase = VerticalFlightPhase.Climb,
            CurrentAltitudeFeet = 12000,
            ClearedAltitudeFeet = 18000,
            VerticalSpeedFpm = 0
        };

        var result = new VerticalManagementEngine().Evaluate(input);

        Assert.Equal(VerticalAdvisoryStatus.HoldCurrentClearance, result.Status);
        Assert.Null(result.EstimatedMinutesToTargetAltitude);
    }

    [Fact]
    public void ClimbWithStaleTrafficOrWeatherRequiresReview()
    {
        var input = Valid(trafficFresh: false) with
        {
            Phase = VerticalFlightPhase.Climb,
            CurrentAltitudeFeet = 12000,
            ClearedAltitudeFeet = 18000,
            VerticalSpeedFpm = 1500
        };

        var result = new VerticalManagementEngine().Evaluate(input);

        Assert.Equal(VerticalAdvisoryStatus.NeedsData, result.Status);
    }

    [Fact]
    public void RejectsInvalidDistanceAndGroundSpeed()
    {
        var badDistance = Valid() with { DistanceToDestinationNm = double.NaN };
        var badSpeed = Valid() with { GroundSpeedKnots = 0 };

        Assert.Equal(VerticalAdvisoryStatus.NeedsData, new VerticalManagementEngine().Evaluate(badDistance).Status);
        Assert.Equal(VerticalAdvisoryStatus.NeedsData, new VerticalManagementEngine().Evaluate(badSpeed).Status);
    }
}
