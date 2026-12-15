using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using ATCX.Core.Traffic;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class TrafficProSeatTests
{
    private readonly DateTimeOffset now = DateTimeOffset.UtcNow.AddMilliseconds(-100);
    private TrafficPicture Picture()
    {
        var p = new TrafficPicture(out var registry);
        var session = p.OpenSimConnectSession();
        var stamp = DateTimeOffset.UtcNow;
        session.PublishOwn(SimConnectAccTrackAdapter.FromOwnAircraft(0, 0, 12000, 230, 90, stamp, "CCA1234", 0)
            with { GroundSpeedKnots = 250 });
        session.ReplaceNearby(stamp, [new(SimConnectAccTrackAdapter.FromNearbyAircraft(1, "AI1",
            0, .02, 12000, 210, 270, stamp, 0)) { AiTrafficState = "enroute" }]);
        var online = SimConnectAccTrackAdapter.FromAiAircraft("P", "PLAYER", 0, .5, 12000, 210, 270, now, 0)
            with { Source = AccTrafficSource.MultiplayerAircraft };
        var provider = registry.Register("other", AccTrafficSource.MultiplayerAircraft, TrafficAccess.Positions);
        Assert.True(p.TryReplaceProvider(provider, now, [new(online)]));
        return p;
    }

    [Fact]
    public void FlightReportsRouteOneLivePictureThroughAllSixCoreSeats()
    {
        var session = new FlightContinuityEngine(new("ZBAD", "ZSJN", "CCA1234", "A320")) { Traffic = Picture() };
        var seats = new HashSet<ControllerPosition>();
        foreach (var phase in Enum.GetValues<FlightPhase>())
        {
            var call = session.Report(phase, DateTimeOffset.UtcNow, Language.ChineseMandarin);
            var traffic = session.ObserveTraffic(DateTimeOffset.UtcNow)!;
            Assert.Equal(phase, session.Phase);
            Assert.Equal(call.Seat, traffic.Seat);
            Assert.False(call.IsOperationalClearance);
            Assert.False(traffic.Degraded);
            seats.Add(traffic.Seat);
            Assert.Equal(traffic.Seat is ControllerPosition.Center or ControllerPosition.Approach or
                ControllerPosition.Departure ? 2 : 1, traffic.Observed);
        }
        Assert.Equal(6, seats.Count);
    }

    [Theory]
    [InlineData(ControllerPosition.Clearance, "request pushback")]
    [InlineData(ControllerPosition.Ground, "request taxi")]
    [InlineData(ControllerPosition.Tower, "request takeoff")]
    [InlineData(ControllerPosition.Departure, "request descent")]
    [InlineData(ControllerPosition.Approach, "request approach")]
    [InlineData(ControllerPosition.Center, "request descent")]
    public void TrafficCannotUpgradeCorePermissions(ControllerPosition seat, string text)
    {
        var p = Picture();
        var engine = new AtcEngine();
        var context = new OperationalContext("ZBAD", "01", true, false, true, true, true, AuthorityMode.AuthorizedSimulation);
        var request = new PilotRequest("CCA1234", text, Language.InternationalEnglish, seat);
        AtcResponse Process(OperationalContext c) => engine.Process(request, new(true), c, p, DateTimeOffset.UtcNow);
        Assert.Equal(DecisionStatus.Blocked, Process(context with { Authority = AuthorityMode.OnlineReadOnly }).Status);
        Assert.Equal(DecisionStatus.NeedsData, Process(context with { TrafficPictureFresh = false }).Status);
        p.Reset();
        Assert.Equal(DecisionStatus.NeedsData, Process(context).Status);
        Assert.False(Process(context).IsOperationalClearance);
    }
}
