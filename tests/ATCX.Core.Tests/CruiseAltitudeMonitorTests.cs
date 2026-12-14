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
    public void DoesNotTreatPlannedAltitudeAsClearance()
    {
        var result = new CruiseAltitudeMonitor().Evaluate(Valid() with
        {
            HasControllerClearance = false
        });
        Assert.Equal(CruiseAltitudeStatus.HoldCurrentClearance, result.Status);
        Assert.Null(result.DeviationFeet);
    }

    [Fact]
    public void MissingClearanceAltitudeRequiresHold()
    {
        var result = new CruiseAltitudeMonitor().Evaluate(Valid() with { ClearedAltitudeFeet = null });
        Assert.Equal(CruiseAltitudeStatus.HoldCurrentClearance, result.Status);
    }

    [Theory]
    [InlineData(false, 35000, 35000, 300)]
    [InlineData(true, double.NaN, 35000, 300)]
    [InlineData(true, 35000, 35000, -1)]
    [InlineData(true, 35000, 35000, 2001)]
    public void InvalidOrStaleInputsRequireDataReview(
        bool fresh, double? current, double? toleranceTarget, double tolerance)
    {
        var result = new CruiseAltitudeMonitor().Evaluate(Valid() with
        {
            PositionFresh = fresh,
            CurrentAltitudeFeet = current,
            ClearedAltitudeFeet = toleranceTarget,
            ToleranceFeet = tolerance
        });
        Assert.Equal(CruiseAltitudeStatus.NeedsData, result.Status);
    }

    [Fact]
    public void CustomToleranceIsApplied()
    {
        var result = new CruiseAltitudeMonitor().Evaluate(Valid() with
        {
            CurrentAltitudeFeet = 35300,
            ToleranceFeet = 350
        });
        Assert.Equal(CruiseAltitudeStatus.OnTarget, result.Status);
    }
}
