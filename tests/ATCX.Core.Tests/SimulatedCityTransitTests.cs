using System.Text.Json;
using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using Xunit;

namespace ATCX.Core.Tests;

// Arbitrary thin strips at the equator. No real chart, city outlines or simulator evidence.
public sealed class SimulatedCityTransitTests
{
    private const string A = "CN-110000", B = "CN-131100", C = "CN-370100", D = "CN-430100";
    private static readonly DateTimeOffset At = new(2026,1,1,0,0,0,TimeSpan.Zero);
    private static readonly SimulatorSource Aircraft = new(4, null, "Test");
    private static double X(double x) => x * 0.0005;
    private static double[][] Strip(double left, double right) =>
        [[X(left),-0.001],[X(right),-0.001],[X(right),0.001],[X(left),0.001],[X(left),-0.001]];

    private static object Polygon(string id, params double[][][] rings) =>
        new { type = "Feature", properties = new { city_id = id }, geometry = new { type = "Polygon", coordinates = rings } };

    private static SimulatedCityAnnouncer Track(params object[] features)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "FeatureCollection",
            atcx = new { source = "https://example.org/synthetic", license = "Test", version = "1", crs = "WGS84",
                effectiveUtc = "2026-01-01T00:00:00Z", expiresUtc = "2026-01-02T00:00:00Z" },
            features
        });
        using var stream = new MemoryStream(bytes);
        return new(SimulatedCityBoundaryIndex.Load(stream), "CCA1234");
    }

    private readonly FlightInputs inputs = new();
    private readonly SimulatedCityAnnouncer route = Track(Polygon(D, Strip(3,4)), Polygon(B, Strip(1,2)),
        Polygon(A, Strip(0,1)), Polygon(C, Strip(2,3)));

    private SimulatedCityCall? Step(int seconds, double x, SimulatedCityAnnouncer? track = null,
        double speed = 400, long generation = 4, bool suspended = false, long seat = 1, double y = 0)
    {
        var now = At.AddSeconds(seconds);
        var sample = new FlightSample(now, false, 26000, 0, speed)
            { Simulator = Aircraft with { Generation = generation } };
        inputs.Publish(FlightSource.Simulator, sample, now);
        return (track ?? route).Observe(inputs.Observe(now), sample, y, X(x), FlightPhase.Cruise,
            ControllerPosition.Center, seat, suspended, now);
    }

    [Fact]
    public void HistoryFollowsDirectionNotRosterAndDoesNotContactAlreadyDepartedCities()
    {
        Assert.Null(Step(0, .5));
        Assert.Equal(A, Step(1, .5)?.CityId);
        Assert.Null(Step(2, 3.5));
        Assert.Null(route.Current);
        Assert.False(route.SegmentUnverified);
        Assert.Equal(new[] { B, C }, route.Transits.Select(c => c.CityId));
        Assert.Equal(new SimulatedCityTransit(B, "衡水", "SIM-160.775"), route.Transits[0]);
        Assert.Equal(D, Step(3, 3.5)?.CityId);
        Assert.Empty(route.Transits);
        Assert.Null(Step(4, .5));
        Assert.Equal(new[] { C, B }, route.Transits.Select(c => c.CityId));
        Assert.Null(Step(4, .5)); // duplicate does not replay history
        Assert.Empty(route.Transits);
    }

    [Fact]
    public void CrossingAnEnclaveRecordsInteriorOnlyAndDoesNotReannounceParent()
    {
        var inner = Strip(1,2);
        var outer = new double[][] { [0,-.01], [X(3),-.01], [X(3),.01], [0,.01], [0,-.01] };
        var nested = Track(Polygon(A, outer, inner), Polygon(B, inner));
        Assert.Null(Step(0,.5,nested));
        Assert.Equal(A, Step(1,.5,nested)?.CityId);
        Assert.Null(Step(2,2.5,nested));
        Assert.Equal(B, Assert.Single(nested.Transits).CityId);
        Assert.Equal(A, nested.Current?.CityId);
    }

    [Theory]
    [InlineData("gap")]
    [InlineData("overlap")]
    [InlineData("small-gap")]
    [InlineData("vertex")]
    [InlineData("edge")]
    public void UncertainInteriorRejectsTheEntireEstimateEvenAfterAValidFirstTransit(string defect)
    {
        var end = defect switch { "gap" => 2.9, "overlap" => 3.1, "small-gap" => 2.99999999, _ => 3 };
        var extra = defect switch
        {
            "vertex" => new double[][] { [X(2.5),0],[X(2.7),.0005],[X(2.3),.0005],[X(2.5),0] },
            "edge" => new double[][] { [X(2.3),0],[X(2.7),0],[X(2.7),.0005],[X(2.3),0] },
            _ => Strip(8,9)
        };
        var track = Track(Polygon(A, Strip(0,1)), Polygon(B, Strip(1,2)), Polygon(C, Strip(2,end)),
            Polygon(D, Strip(3,4)), Polygon("CN-120000", extra));
        Step(0,.5,track);
        Assert.Null(Step(1,3.5,track));
        Assert.True(track.SegmentUnverified);
        Assert.Empty(track.Transits);
        Assert.Equal(D, Step(2,3.5,track)?.CityId);
    }

    [Theory]
    [InlineData("reconnect")]
    [InlineData("generation")]
    [InlineData("seat")]
    [InlineData("suspend")]
    [InlineData("stale")]
    [InlineData("gap")]
    [InlineData("slew")]
    [InlineData("out-of-map")]
    [InlineData("border")]
    [InlineData("stationary")]
    public void TransitsNeverBridgeBreaksOrImplausibleJumps(string reason)
    {
        var speed = reason switch { "slew" => 20, "stationary" => 0, _ => 400 };
        Step(1, .5, speed: speed);
        if (reason == "reconnect") inputs.Publish(FlightSource.Simulator, null, At.AddSeconds(1));
        if (reason == "suspend") route.Suspend();
        if (reason == "gap") Step(2, .5, suspended: true);
        if (reason == "out-of-map") Step(2, 7);
        if (reason == "border") Step(2, 2);
        Assert.Null(Step(reason == "stale" ? 5 : 3, 3.5, generation: reason == "generation" ? 5 : 4,
            seat: reason == "seat" ? 2 : 1, speed: speed));
        Assert.Empty(route.Transits);
        Assert.Null(route.Current);
    }
}
