using System.Text.Json;
using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Radio;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class TransitIsolationTests
{
    // Artificial 55 m strips. Never publish these as city geometry or real route data.
    private static readonly string[] Ids = ["CN-110000","CN-131100","CN-370100","CN-120000"];
    private readonly FlightContinuityEngine session = new(new("ZBAD", "ZSJN", "CCA1234", "A320"));
    private readonly SimulatedCityAnnouncer speaker;
    private readonly FlightAutomation automation;
    private DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(1);
    private const string Normal = "Synthetic plane";

    public TransitIsolationTests()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "FeatureCollection",
            atcx = new { source = "https://example.org/fixture", license = "TEST", version = "1",
                effectiveUtc = "1970-01-01T00:00:00Z", expiresUtc = "1970-01-03T00:00:00Z", crs = "WGS84" },
            features = Ids.Select((id, i) => new
            {
                type = "Feature", properties = new { city_id = id },
                geometry = new { type = "Polygon", coordinates = new double[][][]
                    { [[i/2000d,0], [(i+1)/2000d,0], [(i+1)/2000d,1], [i/2000d,1], [i/2000d,0]] } }
            })
        });
        speaker = new(SimulatedCityBoundaryIndex.Load(new MemoryStream(bytes)), "CCA1234");
        for (var phase = FlightPhase.Pushback; phase <= FlightPhase.Cruise; phase++)
            session.Report(phase, now, Language.ChineseMandarin);
        automation = new(session, resumedAt: now);
        Assert.Equal(ControllerPosition.Center, automation.Handoffs.Owner);
    }

    private SimulatedCityCall? Send(FlightObservation observation, double x) =>
        speaker.Observe(observation, observation.Sample, .5, x / 2000, session.Phase,
            automation.Handoffs.Owner, automation.Handoffs.Id, false, now);

    private SimulatedCityCall? Step(double x, string title = Normal)
    {
        now = now.AddSeconds(1);
        session.Inputs.Publish(FlightSource.Simulator,
            new(now, false, 24000, 0, 400) { Simulator = new(2, "A320", title) }, now);
        return Send(session.Inputs.Observe(now), x);
    }

    [Fact]
    public void ReversalRecordsInFlightOrderWithoutTouchingThePendingAuthorization()
    {
        var context = new OperationalContext("ZSJN", null, true, false, true, true, true,
            AuthorityMode.AuthorizedSimulation);
        Assert.Null(Step(.5));
        Assert.True(automation.Clearances.TryIssue(1, new(ClearanceKind.Descend, AltitudeFeet: 12000), context, now));
        var pending = Assert.IsType<ClearanceRecord>(automation.Clearances.Current);
        foreach (double x in new[] { 3.5, .5, 3.5 })
        {
            Assert.Null(Step(x));
            Assert.False(speaker.SegmentUnverified);
            Assert.Null(speaker.Current);
            Assert.Equal(x > 1 ? new[] { Ids[1], Ids[2] } : new[] { Ids[2], Ids[1] },
                speaker.Transits.Select(t => t.CityId));
            foreach (var t in speaker.Transits)
            {
                Assert.StartsWith("SIM-", t.Channel);
                Assert.False(RadioFrequency.TryParse(t.Channel, out _));
                Assert.False(RadioFrequency.TryParse(t.Channel[4..], out _));
            }
            Assert.Null(Send(session.Inputs.Observe(now), x));
            Assert.Empty(speaker.Transits);
        }
        Assert.Equal(Ids[3], Step(3.6)?.CityId);
        Assert.Same(pending, automation.Clearances.Current);
        Assert.Equal(ClearanceStatus.AwaitingReadback, pending.Status);
        Assert.False(automation.Handoffs.IsPending);
        Assert.Null(automation.ActiveSector);
    }

    [Theory]
    [InlineData("other-mailbox")]
    [InlineData("adapter-aba")]
    [InlineData("disputed")]
    [InlineData("renew-title")]
    public void SuppressInterpolationAcrossIntraGenerationDiscontinuity(string reason)
    {
        Assert.Null(Step(.5));
        var before = session.Inputs.Observe(now);
        if (reason == "adapter-aba")
        {
            session.Inputs.Publish(FlightSource.AircraftAdapter, before.Sample, now);
            session.Inputs.Publish(FlightSource.AircraftAdapter, null, now);
            Assert.Equal(before.SourceRevision, session.Inputs.Observe(now).SourceRevision);
        }
        if (reason == "disputed")
            session.Inputs.Publish(FlightSource.Simulator, before.Sample! with { OnGround = true }, now);
        if (reason == "other-mailbox")
        {
            var another = new FlightInputs();
            now = now.AddSeconds(1);
            another.Publish(FlightSource.Simulator, before.Sample! with { At = now }, now);
            Assert.Equal(before.SourceRevision, another.Observe(now).SourceRevision);
            Assert.Null(Send(another.Observe(now), 3.5));
        }
        else Assert.Null(Step(3.5, reason == "renew-title" ? "Reload" : Normal));
        Assert.Empty(speaker.Transits);
        Assert.Null(speaker.Current);
        Assert.Null(automation.Clearances.Current);
    }
}
