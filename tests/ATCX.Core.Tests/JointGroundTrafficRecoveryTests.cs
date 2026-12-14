using ATCX.Core.Acc;
using ATCX.Core.Airports;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using ATCX.Core.Traffic;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

/// <summary>Composite synthetic evidence; neither geography nor traffic identities describe real airports or flights.</summary>
public sealed class JointGroundTrafficRecoveryTests
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData(Language.ChineseMandarin)]
    [InlineData(Language.InternationalEnglish)]
    public void LossAndRecoveryDoNotTurnGroundAdviceIntoAuthority(Language language)
    {
        var clock = new Clock(DateTimeOffset.UnixEpoch.AddDays(10));
        var flight = new FlightContinuityEngine(new("ZBAD", "ZSJN", "CCA1234", "A320"));
        var host = new SimulationControllerDriver(flight);
        var taxi = new GroundRoute("ZBAD", "synthetic-CCA1234", [
            new("TEST-STAND", new(0.02, 0)), new("TEST-HOLD", new(0.021, 0), "T", true, "17L")
        ], "test-v1");
        var map = new AirportGroundDataset("ZBAD", new("test-v1", "Synthetic", "https://example.invalid/synthetic",
            clock.Now, clock.Now, clock.Now.AddMinutes(1), AirportDataTrust.SyntheticTraining),
            [new("TEST-HOLD", AirportFeatureKind.HoldShortPoint, "TEST-HOLD", [new(0.021, 0)])]);
        var ground = new GroundGuidanceEngine();
        var sample = new AircraftGroundSnapshot(new(0.0209, 0), 0, 0, true, clock.Now);
        var guidance = ground.Evaluate(map, taxi, sample, clock.Now);
        Assert.Equal("Hold short", guidance.NextInstruction!.Action);
        Assert.Contains(guidance.Alerts, x => x.Code == "UNVERIFIED_DATA");
        Assert.Null(host.Automation.Clearances.Current);

        var picture = new TrafficPicture(out var jointRegistry, clock);
        var jointPositions = jointRegistry.Register("isolated-offline-feed", AccTrafficSource.MultiplayerAircraft, TrafficAccess.Positions);
        var primary = picture.OpenSimConnectSession();
        TrafficSample Track(uint id, string call) => new(SimConnectAccTrackAdapter.FromNearbyAircraft(id, call,
            0.021, 0, 0, 0, 0, clock.Now, 0));
        var old = Track(3, "SYN3");
        primary.ReplaceNearby(clock.Now, [old]);
        Assert.True(picture.TryReplaceProvider(jointPositions, clock.Now, [Track(4, "SYN4")]));
        Assert.Equal(2, picture.Read().Targets.Count);

        using var voice = new VoiceTransport();
        var generation = voice.Recover();
        var review = voice.Publish(1, guidance.NextInstruction.MessageEn);
        Assert.True(review!.TextDelivered);
        Assert.True(voice.Fallback(generation, VoiceStage.Recognition, VoiceFault.Disconnected));
        clock.Now += TimeSpan.FromSeconds(1);
        primary.Disconnect();
        flight.Inputs.Publish(FlightSource.Simulator, null, clock.Now);
        Assert.Equal("SYN4", Assert.Single(picture.Read().Targets).Track.Callsign);
        Assert.Null(host.Automation.Clearances.Current);
        var contact = host.Receive(language == Language.ChineseMandarin ? "请求起飞" : "request takeoff", language, clock.Now);
        Assert.False(contact.IsOperationalClearance);
        Assert.True(voice.Publish(2, contact.Message)!.TextDelivered);
        Assert.Null(host.Automation.Clearances.Current);

        clock.Now += TimeSpan.FromSeconds(1);
        var second = picture.OpenSimConnectSession();
        primary.ReplaceNearby(clock.Now, [old]);
        second.ReplaceNearby(clock.Now, [Track(6, "SYN6")]);
        Assert.Contains(picture.Read().Targets, t => t.Track.Callsign == "SYN6");
        Assert.DoesNotContain(picture.Read().Targets, t => t.Track.Callsign == "SYN3");
        Assert.True(voice.Recover() > generation);
        Assert.False(voice.AcceptFinal(generation, 0, true, true));
        host.Tick(clock.Now, language);
        Assert.Null(host.Automation.Clearances.Current);
        clock.Now += TimeSpan.FromSeconds(65);
        Assert.False(ground.Evaluate(map, taxi, sample, clock.Now).GuidanceAvailable);
    }
}
