using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using Xunit;

namespace ATCX.Core.Tests;

// Fictional unit squares, not geographic data or published channels.
public sealed class SimulatedCityAnnouncerTests
{
    private static readonly DateTimeOffset At = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly SimulatedCityBoundaryIndex Map = SimulatedCityBoundaryIndex.Load(new MemoryStream("""
        {"type":"FeatureCollection","atcx":{"source":"https://example.org/test","license":"Synthetic",
         "version":"test","effectiveUtc":"2026-01-01T00:00:00Z","expiresUtc":"2026-01-01T00:01:00Z","crs":"WGS84"},
         "features":[{"type":"Feature","properties":{"city_id":"CN-131100"},"geometry":{"type":"Polygon",
         "coordinates":[[[116,39],[117,39],[117,40],[116,40],[116,39]]]}},
         {"type":"Feature","properties":{"city_id":"CN-370100"},"geometry":{"type":"Polygon",
         "coordinates":[[[116,38],[117,38],[117,39],[116,39],[116,38]]]}}]}
        """u8.ToArray()));
    private readonly FlightInputs inputs = new();
    private readonly SimulatedCityAnnouncer tracker = new(Map, "CCA1234");

    private SimulatedCityCall? Frame(int seconds, double latitude = 39.5, long generation = 1,
        FlightPhase phase = FlightPhase.Cruise, ControllerPosition seat = ControllerPosition.Center,
        bool suspended = false, bool ground = false, long seatId = 1, int age = 0, bool linked = true)
    {
        var at = At.AddSeconds(seconds);
        var sample = new FlightSample(at, ground, 20000, 0, 400) { Simulator = new(generation, null, "A320", linked) };
        var now = at.AddSeconds(age);
        inputs.Publish(FlightSource.Simulator, sample, now);
        return tracker.Observe(inputs.Observe(now), sample, latitude, 116.5, phase, seat, seatId, suspended, now);
    }

    [Fact]
    public void ConfirmedCitiesAreOrderedAndNeverEmitSelectorPrefixes()
    {
        Assert.Null(Frame(0));
        var first = Assert.IsType<SimulatedCityCall>(Frame(1));
        Assert.Equal("CN-131100", first.CityId);
        Assert.Equal("SIM-160.775", first.Channel);
        Assert.Equal("CCA1234，请联系衡水区调，频率160.775。", first.Text);
        Assert.Equal("CCA1234，请联系衡水区调，频率幺六洞点拐拐五。", first.Spoken);
        Assert.Null(Frame(2));
        Assert.Same(first, tracker.Current);
        Assert.Null(Frame(3, 38.5));
        Assert.Null(tracker.Current);
        Assert.Equal("CCA1234，请联系济南区调，频率幺九两点幺两五。", Frame(4, 38.5)?.Spoken);
        Assert.Null(Frame(5));
        Assert.Equal(first, Frame(6));
    }

    [Fact]
    public void BoundaryNoiseUnknownPointsAndReconnectCannotReannounceOrInferCities()
    {
        Assert.Null(Frame(0));
        var first = Assert.IsType<SimulatedCityCall>(Frame(1));
        Assert.Null(Frame(2, 38.5));
        Assert.Null(Frame(3, 39));
        Assert.Null(Frame(4, 44));
        Assert.Null(tracker.Current);
        inputs.Publish(FlightSource.Simulator, null, At.AddSeconds(5));
        Assert.Null(Frame(6, generation: 2));
        Assert.Null(Frame(7, generation: 2));
        Assert.Equal(first, tracker.Current);
        Assert.Null(Frame(8, 38.5, 1));
        Assert.Null(Frame(9, 38.5, 2));
        Assert.Equal("CN-370100", Frame(10, 38.5, 2)?.CityId);
    }

    [Theory]
    [InlineData("approach")]
    [InlineData("departure")]
    [InlineData("handoff")]
    [InlineData("ground")]
    [InlineData("stale")]
    [InlineData("invalid")]
    [InlineData("unbound")]
    [InlineData("duplicate")]
    [InlineData("adapter")]
    [InlineData("seat-revision")]
    [InlineData("generation")]
    public void TwoValidSamplesCannotStraddleInterruptedEvidence(string fault)
    {
        Assert.Null(Frame(0));
        var gap = fault switch
        {
            "approach" => Frame(1, phase: FlightPhase.Approach),
            "departure" => Frame(1, seat: ControllerPosition.Departure),
            "handoff" => Frame(1, suspended: true),
            "ground" => Frame(1, ground: true),
            "stale" => Frame(1, age: 4),
            "invalid" => Frame(1, double.NaN),
            "unbound" => Frame(1, linked: false),
            "duplicate" => Frame(0),
            "adapter" => Conflict(),
            "seat-revision" => Frame(1, seatId: 2),
            _ => Frame(1, generation: 2)
        };
        Assert.Null(gap);
        Assert.Null(tracker.Current);
        Assert.Null(Frame(6, generation: 3, seatId: 3));
        Assert.NotNull(Frame(7, generation: 3, seatId: 3));

        SimulatedCityCall? Conflict()
        {
            inputs.Publish(FlightSource.AircraftAdapter, new(At, true, 0, 0, 0), At);
            return Frame(1);
        }
    }

    [Fact]
    public void RepeatedPollingDoesNotAdvanceAndExpiryWithdrawsCurrentChannel()
    {
        var sample = new FlightSample(At, false, 20000, 0, 400) { Simulator = new(1, null, "A320") };
        inputs.Publish(FlightSource.Simulator, sample, At);
        for (var i = 0; i < 3; ++i)
            Assert.Null(tracker.Observe(inputs.Observe(At), sample, 39.5, 116.5, FlightPhase.Cruise,
                ControllerPosition.Center, 1, false, At));
        Assert.NotNull(Frame(1));
        Assert.Null(Frame(58, 38.5));
        Assert.NotNull(Frame(59, 38.5));
        Assert.Null(Frame(60, 38.5));
        Assert.Null(tracker.Current);
    }
}
