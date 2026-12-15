using System.Text.Json;
using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Radio;
using ATCX.Speech.Audio;
using ATCX.Speech.Doubao;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

// Tiny adjoining rectangles near the equator are artificial test data, not
// administrative boundaries, a flight route or real radio assignments.
public sealed class CityAdvisoryIsolationTests
{
    private const ControllerPosition Center = ControllerPosition.Center;
    private const Language Zh = Language.ChineseMandarin;
    private const string A = "CN-110000", B = "CN-131100", C = "CN-370100";
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddDays(1);
    private static readonly SimulatorSource Aircraft = new(7, "A320", "Synthetic");
    private readonly FlightContinuityEngine flight = new(new("ZBAD", "ZSJN", "CCA1234", "A320"));
    private readonly SimulatedCityAnnouncer cities = new(Boundaries(), "CCA1234");
    private readonly SimulationControllerDriver driver;
    private DateTimeOffset now = Start;
    private FlightSample? sample;

    private static SimulatedCityBoundaryIndex Boundaries()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "FeatureCollection",
            atcx = new { source = "https://example.org/qa", license = "TEST", version = "1",
                effectiveUtc = "1970-01-01T00:00:00Z", expiresUtc = "1970-01-03T00:00:00Z", crs = "WGS84" },
            features = new[] { A, B, C }.Select((id, i) => new
            {
                type = "Feature", properties = new { city_id = id },
                geometry = new { type = "Polygon", coordinates = new double[][][]
                    { [[i,0], [i+1,0], [i+1,1], [i,1], [i,0]] } }
            })
        });
        return SimulatedCityBoundaryIndex.Load(new MemoryStream(bytes));
    }

    public CityAdvisoryIsolationTests()
    {
        for (var p = FlightPhase.Pushback; p <= FlightPhase.Cruise; p++) flight.Report(p, now, Zh);
        driver = new(flight, resumedAt: now);
        Assert.Equal(Center, driver.Automation.Handoffs.Owner);
    }

    private SimulatedCityCall? Next(double lon, long generation = 7)
    {
        now = now.AddSeconds(1);
        sample = new(now, false, 24000, 0, 400) { Simulator = Aircraft with { Generation = generation } };
        flight.Inputs.Publish(FlightSource.Simulator, sample, now);
        return Send(lon, sample);
    }

    private SimulatedCityCall? Send(double lon, FlightSample? incoming) =>
        cities.Observe(flight.Inputs.Observe(now), incoming, 0.5, lon, flight.Phase,
            driver.Automation.Handoffs.Owner, driver.Automation.Handoffs.Id, false, now);

    [Fact]
    public void JitterAndRepeatedPacketsCannotAnnounceAnUnconfirmedCrossing()
    {
        var names = new List<string>();
        foreach (double lon in new[] { .5,.5, 1.5,.5,.5, 1.5,2.5,1.5,1.5, 2.5,2.5, 1.5,1.5 })
        {
            if (Next(lon) is { } call) names.Add(call.CityId);
            Assert.Null(Send(lon, sample));
        }
        Assert.Equal(new[] { A,B,C,B }, names);
        Assert.False(driver.Automation.Handoffs.IsPending);
        Assert.Null(driver.Automation.ActiveSector);
        Assert.Null(driver.Automation.Clearances.Current);
    }

    [Theory]
    [InlineData("generation")]
    [InlineData("aba")]
    [InlineData("unstamped")]
    [InlineData("conflict")]
    [InlineData("copy")]
    [InlineData("expired")]
    [InlineData("border")]
    public void EvidenceOnOppositeSidesOfAGapCannotCombine(string change)
    {
        Assert.Null(Next(.5));
        if (change == "aba") flight.Inputs.Publish(FlightSource.Simulator, null, now);
        if (change == "conflict")
        {
            flight.Inputs.Publish(FlightSource.AircraftAdapter, sample! with { OnGround = true }, now);
            Assert.Null(Send(.5, sample));
            flight.Inputs.Publish(FlightSource.AircraftAdapter, null, now);
        }
        if (change == "unstamped") Assert.Null(Next(.5, 0));
        if (change == "copy") Assert.Null(Send(.5, sample! with { }));
        if (change == "expired") { now = now.AddSeconds(4); Assert.Null(Send(.5, sample)); }
        if (change == "border") Assert.Null(Next(1 - 1e-11));
        long generation = change == "generation" ? 8 : 7;
        Assert.Null(Next(.5, generation));
        Assert.Null(cities.Current);
        Assert.Equal(A, Next(.5, generation)?.CityId);
    }

    private sealed class NoRadio : IAircraftRadioAdapter
    {
        public RadioAdapterKind Kind => RadioAdapterKind.SimConnectGeneric;
        public int Calls;
        public Task<RadioState> ReadStateAsync(CancellationToken token = default)
        { Calls++; throw new InvalidOperationException(); }
        public Task SetStandbyAsync(ComRadio radio, RadioFrequency frequency, CancellationToken token = default)
        { Calls++; throw new InvalidOperationException(); }
        public Task SwapActiveStandbyAsync(ComRadio radio, CancellationToken token = default)
        { Calls++; throw new InvalidOperationException(); }
    }

    [Fact]
    public async Task SpeakerFailureKeepsTextButCannotTuneOrAcknowledgeAltitude()
    {
        Assert.Null(Next(1.5));
        var core = driver.Automation.Clearances;
        var context = new OperationalContext("ZSJN", null, true, false, true, true, true,
            AuthorityMode.AuthorizedSimulation);
        Assert.True(core.TryIssue(1, new(ClearanceKind.Descend, AltitudeFeet: 12000), context, now));
        var original = Assert.IsType<ClearanceRecord>(core.Current);
        var call = Assert.IsType<SimulatedCityCall>(Next(1.5));
        Assert.Equal(B, call.CityId);
        Assert.Contains("衡水区调", call.Spoken);
        Assert.DoesNotContain("区域", call.Spoken);
        Assert.DoesNotContain("SIM-", call.Spoken);
        Assert.Null(AviationPhraseParser.ParseText(call.Spoken, Zh)?.Instruction);
        var adapter = new NoRadio();
        var tuning = new RadioTuningService(adapter);
        foreach (var com in Enum.GetValues<ComRadio>())
        foreach (var text in new[] { call.Text, call.Spoken, call.Channel, call.Channel[4..] })
            Assert.Equal(RadioOperationStatus.InvalidFrequency,
                (await tuning.ApplyHandoverAsync(com, text, true, true)).Status);
        Assert.Equal(0, adapter.Calls);

        // Exercise the real scheduler with unavailable playback, not a device or TTS.
        var voices = new ControllerVoiceAssignments();
        voices.SetSelection(new(Center, "test", null));
        using var radio = new VoiceRadio(voices);
        using var transport = new VoiceTransport();
        var generation = transport.Recover();
        Assert.True(radio.Bind(generation, Center));
        var receipt = Assert.IsType<VoiceDelivery>(transport.Publish(1, call.Text));
        var contact = new FlightContact(flight.Phase, Center, Zh, TrackingMode.Simulator,
            NavigationMode.Unavailable, call.Spoken);
        var status = await radio.EnqueueAsync(generation, "city", contact,
            (_,_,_) => Task.FromResult(VoiceResult.Unavailable));
        Assert.Equal(RadioStatus.Unavailable, status);
        Assert.True(transport.Fallback(generation, VoiceStage.Playback, VoiceFault.Device));
        radio.Suspend();
        Assert.True(receipt.TextDelivered);
        Assert.Empty(transport.Pending);
        Assert.False(transport.MarkPlayed(1, generation));
        Assert.True(radio.Bind(transport.Recover(), Center));
        Assert.Null(Next(1.5));
        Assert.Same(original, core.Current);
        Assert.Equal(ClearanceStatus.AwaitingReadback, core.Current.Status);
        Assert.Equal(Center, driver.Automation.Handoffs.Owner);
        Assert.False(driver.Automation.Handoffs.IsPending);
    }
}
