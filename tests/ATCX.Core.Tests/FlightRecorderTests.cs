using System.Security.Cryptography;
using System.Text;
using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Recording;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class FlightRecorderTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private const Language En = Language.InternationalEnglish;

    private sealed class Trusted : ISimulationController
    {
        public int Step;
        public OperationalContext Evidence = new("ZBAD", "17L", true, false, true, true, true,
            AuthorityMode.AuthorizedSimulation);
        public SimulationInput? Poll(SimulationFrame frame) => Step++ switch
        {
            0 => new SimulationInput.Issue(frame, 1, new(ClearanceKind.Route, "R1"), Evidence),
            1 => new SimulationInput.Readback(frame, 1, Flight.Callsign, new(ClearanceKind.Route, "R2"), Evidence),
            2 => new SimulationInput.Readback(frame, 1, Flight.Callsign, new(ClearanceKind.Route, "R1"), Evidence),
            _ => null
        };
        public bool VerifyReference(FlightIdentity flight, NavigationEvidence navigation, ClearanceInstruction instruction) =>
            flight == Flight && instruction.Route == "R1";
    }

    private static SimulationControllerDriver New(int capacity = 256, Trusted? controller = null)
    {
        var engine = new FlightContinuityEngine(Flight) { Navigation = new("ZBAD", "ZSJN", "2612", "2612") };
        engine.Inputs.Publish(FlightSource.Simulator, new(At, true, 0, 0, 0), At);
        return new(engine, controller, recordingCapacity: capacity);
    }

    [Fact]
    public void RecordsRealCoreOutcomesAndNotPilotSecrets()
    {
        var driver = New(controller: new Trusted());
        for (int i = 0; i < 3; i++) driver.Tick(At.AddSeconds(i), En);
        Assert.Equal(ClearanceStatus.Active, driver.Automation.Clearances.Current!.Status);
        driver.Receive("private-secret-not-for-export", En, At.AddSeconds(3));
        driver.Close(At.AddSeconds(4));
        var saved = driver.Recorder.Snapshot();
        var events = saved.Events;
        Assert.Equal(FlightEventKind.Start, events[0].Kind);
        Assert.Equal(FlightEventKind.End, events[^1].Kind);
        Assert.Contains(events, x => x.Kind == FlightEventKind.Link && !x.Connected);
        Assert.Contains(events, x => x.Kind == FlightEventKind.AtcContact && x.Language == En);
        Assert.Contains(events, x => x.Kind == FlightEventKind.PilotReport);
        Assert.Equal(new bool?[] { false, true },
            events.Where(x => x.Kind == FlightEventKind.Readback).Select(x => x.Accepted));
        Assert.Contains(events, x => x.Status == ClearanceStatus.AwaitingReadback && x.ClearanceId == 1);
        Assert.Contains(events, x => x.Status == ClearanceStatus.Active && x.Instruction == ClearanceKind.Route);
        Assert.Contains(events, x => x.Status == ClearanceStatus.Interrupted);
        Assert.Equal(Enumerable.Range(1, events.Count).Select(n => (long)n), events.Select(x => x.Sequence));
        var file = FlightArchive.Export(saved);
        var plain = Encoding.UTF8.GetString(file.AsSpan(40));
        foreach (var secret in new[] { "CCA1234", "ZBAD", "private-secret", "R1", "A320", "ZSJN" })
            Assert.DoesNotContain(secret, plain);
        var decoded = FlightArchive.Read(file);
        Assert.Equal(saved.Session, decoded.Session);
        Assert.Equal(events.ToArray(), decoded.Events.ToArray());
        Assert.Equal(file, FlightArchive.Export(decoded));
    }

    [Fact]
    public void SupportsDirectReadbackAndCannotReopenClosedDriver()
    {
        var source = new Trusted();
        var driver = New(controller: source);
        driver.Tick(At, En);
        var core = driver.Automation.Clearances;
        Assert.True(core.TryReadback(1, Flight.Callsign, new(ClearanceKind.Route, "R1"), source.Evidence, At));
        var readback = Assert.Single(driver.Recorder.Snapshot().Events, x => x.Kind == FlightEventKind.Readback);
        Assert.True(readback.Accepted);
        driver.Close(At);
        var snapshot = driver.Recorder.Snapshot();
        driver.Close(At.AddSeconds(1));
        driver.Recorder.TrafficUnavailable(At.AddMinutes(1));
        Assert.Equal(snapshot.Events.ToArray(), driver.Recorder.Snapshot().Events.ToArray());
        Assert.Null(driver.Tick(At.AddSeconds(2), En));
    }

    [Fact]
    public void TrafficIsAggregatedAndUnknownIsNotAnEmptyFeed()
    {
        var driver = New();
        var recorder = driver.Recorder;
        var sample = new AccRadarTrack("redact-me", "secret", new(39, 110), 10000, 250, 70,
            AccTrafficSource.UnclassifiedAircraft, At);
        AccRadarTrack[] tracks = [sample, sample with { Source = AccTrafficSource.AiAircraft },
            sample with { Source = AccTrafficSource.MultiplayerAircraft }, sample with { UpdatedAtUtc = At.AddMinutes(-1) },
            sample with { Source = AccTrafficSource.TrainingTarget }, sample with { Source = AccTrafficSource.OwnAircraft }];
        recorder.Traffic(tracks, At);
        recorder.Traffic(tracks, At.AddSeconds(1));
        recorder.TrafficUnavailable(At.AddSeconds(2));
        recorder.TrafficUnavailable(At.AddSeconds(3));
        recorder.Traffic([], At.AddSeconds(4));
        var rows = FlightArchive.Read(FlightArchive.Export(recorder.Snapshot())).Events
            .Where(x => x.Kind == FlightEventKind.Traffic).ToArray();
        Assert.Equal(3, rows.Length);
        Assert.Equal(new TrafficSummary(1, 1, 1, 1, 1), rows[0].Traffic);
        Assert.Null(rows[1].Traffic);
        Assert.Equal(new TrafficSummary(0, 0, 0, 0, 0), rows[2].Traffic);
        Assert.DoesNotContain("redact-me", Encoding.UTF8.GetString(FlightArchive.Export(recorder.Snapshot())));
    }

    [Fact]
    public void DistinctFlightsHaveSeparateImmutableOrderedSnapshots()
    {
        var driver = New(4);
        var before = driver.Recorder.Snapshot();
        Assert.Empty(FlightArchive.Read(FlightArchive.Export(before)).Events);
        Assert.NotEqual(before.Session, New().Recorder.Snapshot().Session);
        driver.Receive("pushing back", En, At);
        driver.Receive("pushback complete", En, At.AddMinutes(1));
        driver.Recorder.TrafficUnavailable(At);
        var after = FlightArchive.Read(FlightArchive.Export(driver.Recorder.Snapshot()));
        Assert.Empty(before.Events);
        Assert.Equal(4, after.Events.Count);
        Assert.True(after.Dropped > 0);
        Assert.Equal(after.Dropped + 1, after.Events[0].Sequence);
        Assert.True(after.Events[^1].ClockAdjusted);
        Assert.Equal(TimeSpan.FromMinutes(1).Ticks, after.Events[^1].ElapsedTicks);
        Assert.Equal(FlightPhase.Pushback, after.Events[^1].Phase);
        Assert.Throws<NotSupportedException>(() => ((IList<FlightEvent>)after.Events).Clear());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(65537)]
    public void RejectsInvalidCapacity(int capacity) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => New(capacity));

    [Theory]
    [InlineData("version")]
    [InlineData("digest")]
    [InlineData("truncated")]
    [InlineData("oversize")]
    [InlineData("order")]
    [InlineData("negative")]
    [InlineData("bad-enum")]
    [InlineData("duplicate")]
    [InlineData("unexpected")]
    [InlineData("null")]
    public void RejectsBrokenOrAmbiguousRecordingEvenWithNewChecksum(string kind)
    {
        var driver = New();
        driver.Tick(At, En);
        driver.Close(At.AddSeconds(1));
        var input = FlightArchive.Export(driver.Recorder.Snapshot());
        if (kind == "version") input[7] = (byte)'2';
        else if (kind == "digest") input[^1] ^= 1;
        else if (kind == "truncated") input = input[..30];
        else if (kind == "oversize") input = new byte[FlightArchive.MaxBytes + 1];
        else
        {
            var json = Encoding.UTF8.GetString(input, 40, input.Length - 40);
            var changed = kind switch
            {
                "order" => json.Replace("\"Sequence\":2", "\"Sequence\":1"),
                "negative" => json.Replace("\"ElapsedTicks\":0", "\"ElapsedTicks\":-1"),
                "bad-enum" => json.Replace("\"Phase\":0", "\"Phase\":333"),
                "duplicate" => json.Replace("\"Dropped\":0", "\"Dropped\":0,\"Dropped\":0"),
                "unexpected" => json.Replace("\"Dropped\":0", "\"Dropped\":0,\"Live\":true"),
                _ => json.Replace("\"Events\":[", "\"Events\":[null,")
            };
            Assert.NotEqual(json, changed);
            var bytes = Encoding.UTF8.GetBytes(changed);
            input = [..input[..8], ..SHA256.HashData(bytes), ..bytes];
        }
        Assert.Throws<InvalidDataException>(() => FlightArchive.Read(input));
    }
}
