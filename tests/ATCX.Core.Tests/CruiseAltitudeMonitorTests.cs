using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class CruiseAltitudeMonitorTests
{
    private static CruiseAltitudeInput Valid() =>
        new("CCA1234", 35000, 35000, PositionFresh: true, HasControllerClearance: true);

    [Fact]
    public void ReportsOnTargetInsideDefaultTolerance()
    {
        var result = new CruiseAltitudeMonitor().Evaluate(Valid() with { CurrentAltitudeFeet = 35250 });
        Assert.Equal(CruiseAltitudeStatus.OnTarget, result.Status);
        Assert.Equal(250, result.DeviationFeet);
    }

    [Fact]
    public void ReportsAltitudeAboveClearedLevelOutsideTolerance()
    {
        var result = new CruiseAltitudeMonitor().Evaluate(Valid() with { CurrentAltitudeFeet = 35400 });
        Assert.Equal(CruiseAltitudeStatus.AboveClearedAltitude, result.Status);
        Assert.Equal(400, result.DeviationFeet);
        Assert.Contains("不自动下达", result.Message);
    }

    [Fact]
    public void ReportsAltitudeBelowClearedLevelOutsideTolerance()
    {
        var result = new CruiseAltitudeMonitor().Evaluate(Valid() with { CurrentAltitudeFeet = 34600 });
        Assert.Equal(CruiseAltitudeStatus.BelowClearedAltitude, result.Status);
        Assert.Equal(-400, result.DeviationFeet);
    }

    [Fact]
    public void PlannedCruiseAltitudeIsNotAControllerClearance()
    {
        var result = new CruiseAltitudeMonitor().Evaluate(Valid() with { HasControllerClearance = false });
        Assert.Equal(CruiseAltitudeStatus.HoldCurrentClearance, result.Status);
        Assert.Null(result.DeviationFeet);
    }

    [Fact]
    public void MissingOrInvalidClearanceRequiresHold()
    {
        var missing = new CruiseAltitudeMonitor().Evaluate(Valid() with { ClearedAltitudeFeet = null });
        var invalid = new CruiseAltitudeMonitor().Evaluate(Valid() with { ClearedAltitudeFeet = double.NaN });
        Assert.Equal(CruiseAltitudeStatus.HoldCurrentClearance, missing.Status);
        Assert.Equal(CruiseAltitudeStatus.HoldCurrentClearance, invalid.Status);
    }

    [Theory]
    [InlineData(false, 35000d, 300d)]
    [InlineData(true, double.NaN, 300d)]
    [InlineData(true, double.PositiveInfinity, 300d)]
    [InlineData(true, 35000d, -1d)]
    [InlineData(true, 35000d, 2001d)]
    public void StaleOrInvalidInputsRequireDataReview(bool fresh, double current, double tolerance)
    {
        var result = new CruiseAltitudeMonitor().Evaluate(Valid() with
        {
            PositionFresh = fresh,
            CurrentAltitudeFeet = current,
            ToleranceFeet = tolerance
        });
        Assert.Equal(CruiseAltitudeStatus.NeedsData, result.Status);
        Assert.Null(result.DeviationFeet);
    }

    [Fact]
    public void AppliesConfiguredToleranceAtBoundary()
    {
        var result = new CruiseAltitudeMonitor().Evaluate(Valid() with
        {
            CurrentAltitudeFeet = 35300,
            ToleranceFeet = 300
        });
        Assert.Equal(CruiseAltitudeStatus.OnTarget, result.Status);
    }

    [Fact]
    public void NormalizesMissingCallsignWithoutThrowing()
    {
        var result = new CruiseAltitudeMonitor().Evaluate(Valid() with { Callsign = " " });
        Assert.Equal("UNKNOWN", result.Callsign);
    }
}
