using ATCX.Core.Acc;
using ATCX.Core.Airports;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class GroundGuidanceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
    private static AirportGroundDataset Dataset(AirportDataTrust trust = AirportDataTrust.SyntheticTraining,
        DateTimeOffset? expires = null) => new("ZBAD",
        new AirportDataProvenance("2026.12-training", "test fixture", "local://test",
            Now, Now, expires, trust),
        [
            new AirportFeature("TWY-A", AirportFeatureKind.Taxiway, "A",
                [new GeoPoint(39.51, 116.40), new GeoPoint(39.511, 116.401)]),
            new AirportFeature("HS-A", AirportFeatureKind.HoldShortPoint, "A1",
                [new GeoPoint(39.511, 116.401)]),
            new AirportFeature("R-1", AirportFeatureKind.RestrictedArea, "Restricted",
                [new GeoPoint(39.509,116.399),new GeoPoint(39.512,116.399),
                 new GeoPoint(39.512,116.403),new GeoPoint(39.509,116.403)])
        ]);
    private static GroundRoute Route(string version = "2026.12-training") => new("ZBAD", "R1",
        [new GroundRouteNode("START", new GeoPoint(39.510,116.400), "A"),
         new GroundRouteNode("A1", new GeoPoint(39.511,116.401), "A", true, "18L")], version);
    private static AircraftGroundSnapshot Aircraft(DateTimeOffset? at = null) =>
        new(new GeoPoint(39.510,116.400), 0, 8, true, at ?? Now);

    [Fact]
    public void ProducesStepwiseInstructionAndProgress()
    {
        var result = new GroundGuidanceEngine().Evaluate(Dataset(), Route(), Aircraft(), Now);
        Assert.True(result.GuidanceAvailable);
        Assert.NotNull(result.NextInstruction);
        Assert.Equal("A", result.NextInstruction!.TaxiwayOrTarget);
        Assert.InRange(result.RouteProgressPercent, 0, 100);
        Assert.Contains(result.Alerts, a => a.Code == "UNVERIFIED_DATA");
        Assert.Contains(result.Alerts, a => a.Code == "ROUTE_HOLD_SHORT");
    }

    [Fact]
    public void ExpiredDatasetFailsClosed()
    {
        var result = new GroundGuidanceEngine().Evaluate(Dataset(expires: Now.AddMinutes(-1)), Route(), Aircraft(), Now);
        Assert.False(result.GuidanceAvailable);
        Assert.Null(result.NextInstruction);
    }

    [Fact]
    public void RouteVersionMismatchFailsClosed()
    {
        var result = new GroundGuidanceEngine().Evaluate(Dataset(), Route("old"), Aircraft(), Now);
        Assert.False(result.GuidanceAvailable);
    }

    [Fact]
    public void StaleAircraftTelemetryFailsClosed()
    {
        var result = new GroundGuidanceEngine().Evaluate(Dataset(), Route(), Aircraft(Now.AddSeconds(-10)), Now);
        Assert.False(result.GuidanceAvailable);
    }

    [Fact]
    public void VerifiedDatasetDoesNotEmitUnverifiedWarning()
    {
        var result = new GroundGuidanceEngine().Evaluate(Dataset(AirportDataTrust.VerifiedOfficial, Now.AddDays(30)), Route(), Aircraft(), Now);
        Assert.DoesNotContain(result.Alerts, a => a.Code == "UNVERIFIED_DATA");
    }

    [Fact]
    public void OfficialDatasetWithoutExpiryStillShowsUnverifiedWarning()
    {
        var result = new GroundGuidanceEngine().Evaluate(
            Dataset(AirportDataTrust.VerifiedOfficial), Route(), Aircraft(), Now);
        Assert.Contains(result.Alerts, a => a.Code == "UNVERIFIED_DATA");
        Assert.Equal("训练数据：仅供模拟", result.Status);
    }

    [Fact]
    public void OfficialDatasetWithoutExpiryIsNotOperationallyTrusted()
    {
        Assert.False(Dataset(AirportDataTrust.VerifiedOfficial).IsOperationallyTrusted(Now));
        Assert.True(Dataset(AirportDataTrust.VerifiedOfficial, Now.AddDays(30)).IsOperationallyTrusted(Now));
    }

    [Fact]
    public void ReachingRouteHoldShortPointProducesExplicitStopAndWaitInstruction()
    {
        var aircraft = Aircraft() with
        {
            Position = new GeoPoint(39.511, 116.401),
            GroundSpeedKnots = 0
        };
        var result = new GroundGuidanceEngine().Evaluate(Dataset(), Route(), aircraft, Now);

        Assert.True(result.GuidanceAvailable);
        Assert.Equal(GroundMovementState.Holding, result.MovementState);
        Assert.Equal("Hold short", result.NextInstruction!.Action);
        Assert.Contains("STOP", result.NextInstruction.MessageEn);
        Assert.Contains(result.Alerts, a => a.Code == "HOLD_SHORT_STOP");
    }

    [Fact]
    public void ApproachingRouteHoldShortPointWarnsToStopBeforeMarking()
    {
        var aircraft = Aircraft() with
        {
            Position = new GeoPoint(39.5108, 116.4008),
            GroundSpeedKnots = 8
        };
        var result = new GroundGuidanceEngine().Evaluate(Dataset(), Route(), aircraft, Now);

        Assert.Contains(result.Alerts, a => a.Code is "ROUTE_HOLD_SHORT" or "HOLD_SHORT_STOP");
        Assert.Contains("等待点", result.Alerts.Single(a => a.Code is "ROUTE_HOLD_SHORT" or "HOLD_SHORT_STOP").MessageZh);
    }

    [Fact]
    public void RestrictedAreaOccupancyRaisesCriticalAlert()
    {
        var aircraft = Aircraft() with { Position = new GeoPoint(39.510, 116.401) };
        var result = new GroundGuidanceEngine().Evaluate(Dataset(), Route(), aircraft, Now);
        Assert.Contains(result.Alerts, a => a.Code == "RESTRICTED_AREA" && a.Severity == GroundAlertSeverity.Critical);
    }
}
