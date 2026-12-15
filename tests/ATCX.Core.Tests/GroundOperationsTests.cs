using System.Security.Cryptography;
using System.Text.Json;
using ATCX.Core.Acc;
using ATCX.Core.Airports;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using Xunit;

namespace ATCX.Core.Tests;

// Entirely artificial local shapes. Not airport reference data or an MSFS validation.
public sealed class GroundOperationsTests
{
    private static readonly DateTimeOffset T = new(2026,12,14,0,0,0,TimeSpan.Zero);
    private static readonly GeoPoint Start = new(0, 0);
    private static readonly GeoPoint Mid = new(0, .001);
    private static readonly GeoPoint Hold = new(0, .002);
    private static readonly OperationalContext Context = new("TEST","17L",true,false,true,true,true,AuthorityMode.AuthorizedSimulation);
    private static readonly ClearanceInstruction Taxi = new(ClearanceKind.Taxi,"A1");
    private static readonly FlightIdentity Identity = new("TEST","DEST","CCA1234","A320");
    private static GroundPackage Fixture(string version="V1", string airport="TEST")
    {
        const string json = """
        {"type":"FeatureCollection","features":[
        {"type":"Feature","id":"A","properties":{"kind":"Taxiway"},"geometry":{"type":"LineString","coordinates":[[0,0],[0.001,0],[0.002,0]]}},
        {"type":"Feature","id":"S","properties":{"kind":"Stand"},"geometry":{"type":"Point","coordinates":[0,0]}},
        {"type":"Feature","id":"H","properties":{"kind":"HoldShortPoint"},"geometry":{"type":"Point","coordinates":[0.002,0]}},
        {"type":"Feature","id":"R","properties":{"kind":"Runway","name":"17L"},"geometry":{"type":"Polygon","coordinates":[[[0.0025,-0.01],[0.003,-0.01],[0.003,0.01],[0.0025,0.01],[0.0025,-0.01]]]}},
        {"type":"Feature","id":"X","properties":{"kind":"RestrictedArea"},"geometry":{"type":"Polygon","coordinates":[[[0.0004,0.0001],[0.0006,0.0001],[0.0006,0.0003],[0.0004,0.0003],[0.0004,0.0001]]]}}
        ]}
        """;
        return new("CN","2612","Synthetic fixture only","local://fixture",T.AddDays(-1),T.AddDays(1),json,
            new(airport,version,[new("S",Start),new("M",Mid),new("H",Hold,true,"17L")],
                [new("S","M","A"),new("M","H","A")]),
            [new("P1",GroundLeg.Pushback,["S","M"]),new("A1",GroundLeg.TaxiOut,["S","M","H"]),
              new("A2",GroundLeg.TaxiOut,["M","H"]),new("I1",GroundLeg.TaxiIn,["M","S"])]);
    }

    private sealed class Registry
    {
        public readonly GroundDeployment Data;
        public readonly HashSet<string> Allowed = new();
        public Registry() => Data = new((region, airport, version, cycle, digest, now) =>
            region=="CN" && cycle=="2612" && Allowed.Contains(digest));
        public byte[] Review(GroundPackage p)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(p);
            Allowed.Add(Convert.ToHexString(SHA256.HashData(bytes)));
            return bytes;
        }

        public void Activate(GroundPackage p) => Assert.True(Data.Activate(Review(p),T.AddMinutes(-1)));
    }

    [Fact]
    public void ExactReviewExpiryRevocationAndRollback()
    {
        var r = new Registry();
        var v1 = r.Review(Fixture());
        Assert.False(r.Data.Activate([.. v1,32],T));
        Assert.True(r.Data.Activate(v1,T));
        Assert.Equal(AirportDataTrust.ImportedUnverified,r.Data.Current(T)!.Provenance.Trust);
        var v2 = r.Review(Fixture("V2"));
        Assert.True(r.Data.Activate(v2,T));
        Assert.True(r.Data.Rollback(T));
        Assert.Equal("V1",r.Data.CurrentVersion);
        Assert.Equal(3,r.Data.Revision);
        r.Allowed.Clear();
        Assert.Null(r.Data.Current(T));
        Assert.False(r.Data.Rollback(T));
        r.Review(Fixture());
        Assert.Null(r.Data.Current(T));
        Assert.True(r.Data.Activate(v1,T));
        Assert.Null(r.Data.Current(T.AddDays(1)));
        Assert.False(r.Data.Activate(v1,T));
    }

    [Theory]
    [InlineData("unverified")]
    [InlineData("future")]
    [InlineData("expired")]
    [InlineData("wrong-airac")]
    [InlineData("wrong-taxiway")]
    [InlineData("unmarked-hold")]
    [InlineData("unreviewed-path")]
    [InlineData("through-hold")]
    [InlineData("crossing-fence")]
    [InlineData("edge-contact")]
    [InlineData("unclosed")]
    [InlineData("duplicate-route")]
    [InlineData("wrong-stand")]
    [InlineData("missing-node")]
    public void MalformedTopologyOrConflictingReviewCannotReplaceActive(string fault)
    {
        var r = new Registry();
        r.Activate(Fixture());
        var p = Fixture("V2");
        var g = p.Network;
        var bad = fault switch
        {
            "future" => p with { Published=T.AddSeconds(1) },
            "expired" => p with { Expires=T },
            "wrong-airac" => p with { Airac="2600" },
            "wrong-taxiway" => p with { Network=g with { Edges=[new("S","M","Q"),new("M","H","A")] }},
            "unmarked-hold" => p with { Network=g with { Nodes=[new("S",Start),new("M",Mid),new("H",Hold)] }},
            "unreviewed-path" => p with { Network=g with { Edges=[new("S","M","A")] }},
            "through-hold" => p with { Paths=[new("A1",GroundLeg.TaxiIn,["H","M","S"])] },
            "crossing-fence" => p with { GeoJson=p.GeoJson.Replace(",0.0001]",",-0.0001]") },
            "edge-contact" => p with { GeoJson=p.GeoJson.Replace(",0.0001]",",0]") },
            "unclosed" => p with { GeoJson=p.GeoJson.Replace("0.0025,-0.01]]]","0.0025,-0.02]]]") },
            "duplicate-route" => p with { Paths=[..p.Paths,p.Paths[0]] },
            "wrong-stand" => p with { Paths=[new("P1",GroundLeg.Pushback,["M","S"])] },
            "missing-node" => p with { Paths=[new("A1",GroundLeg.TaxiOut,["S","Z","H"])] },
            _ => p
        };
        var bytes = fault == "unverified" ? JsonSerializer.SerializeToUtf8Bytes(bad) : r.Review(bad);
        Assert.False(r.Data.Activate(bytes,T));
        Assert.Equal("V1",r.Data.CurrentVersion);
    }

    private sealed class Scenario
    {
        public readonly Registry R = new();
        public readonly FlightContinuityEngine Session = new(Identity);
        public readonly FlightAutomation Host;
        public readonly GroundOperations Ground;
        public ClearanceSession Core => Host.Clearances;
        public OperationalContext Evidence;
        public FlightSample Sample = null!;
        public Scenario(FlightPhase phase = FlightPhase.TaxiOut, bool tower = false)
        {
            var airport = phase==FlightPhase.TaxiIn ? "DEST" : "TEST";
            R.Activate(Fixture(airport:airport));
            Evidence = Context with { AirportIcao=airport };
            for (int i=1;i<=(int)phase;++i) Session.Report((FlightPhase)i,T,Language.InternationalEnglish);
            if (tower) new FlightDialogue(Session).Receive("at holding point",Language.InternationalEnglish,T);
            Publish(T);
            Host = new(Session, i => R.Data.Resolve(Identity,Session.Phase,i,T) != null,resumedAt:T);
            if (phase == FlightPhase.AtStand)
            {
                Assert.True(Host.Offer(ControllerPosition.Ground,T));
                Assert.True(Host.Accept(Host.Handoffs.Id,ControllerPosition.Ground,T));
                Assert.True(Host.Complete(Host.Handoffs.Id,ControllerPosition.Ground,T));
            }
            Ground = new(Host,R.Data);
        }
        public void Publish(DateTimeOffset at,double speed=0,long generation=1)
        {
            Sample = new(at,true,0,0,speed) { Simulator=new(generation,"A320","Fixture") };
            Session.Inputs.Publish(FlightSource.Simulator,Sample,at);
        }
        public GroundScene At(GeoPoint here, DateTimeOffset? now=null) =>
            Ground.Observe(Sample,new(here,90,Sample.GroundSpeedKnots,true,Sample.At),now??Sample.At);
        public void Issue(long id,ClearanceInstruction instruction)
        {
            Assert.True(Core.TryIssue(id,instruction,Evidence,T));
            Assert.True(Core.TryReadback(id,Identity.Callsign,instruction,Evidence,T));
        }
    }

    [Fact]
    public void OnlyBoundGroundStartsCarryActiveReadbackWithoutExtendingDeadlines()
    {
        var registry = new Registry();
        registry.Activate(Fixture());
        var session = new FlightContinuityEngine(Identity);
        var now = T;
        var host = new FlightAutomation(session, i => registry.Data.Resolve(Identity, session.Phase, i, now) != null);
        var core = host.Clearances;
        var ground = new GroundOperations(host, registry.Data);
        var push = new ClearanceInstruction(ClearanceKind.Pushback,"P1");
        var taxi = new ClearanceInstruction(ClearanceKind.Taxi,"A2");
        FlightSample fix = null!;
        void Publish(int seconds, double speed)
        {
            now = T.AddSeconds(seconds);
            fix = new(now,true,0,0,speed) { Simulator = new(1,"A320","Fixture") };
            session.Inputs.Publish(FlightSource.Simulator,fix,now);
        }
        GroundScene At(GeoPoint p) => ground.Observe(fix,new(p,90,fix.GroundSpeedKnots,true,now),now);
        void Move(int second, double speed, FlightMilestoneKind kind)
        {
            Publish(second,speed);
            Assert.NotNull(host.Observe(new(Identity,second,session.Inputs.Observe(now),kind,"TEST"),
                now,Language.InternationalEnglish));
        }
        Publish(0,0);
        Assert.True(host.Offer(ControllerPosition.Ground,now));
        Assert.True(host.Accept(host.Handoffs.Id,ControllerPosition.Ground,now));
        Assert.True(host.Complete(host.Handoffs.Id,ControllerPosition.Ground,now));
        Assert.True(core.TryIssue(1,push,Context,now));
        Assert.True(core.TryReadback(1,Identity.Callsign,push,Context,now));
        var first = core.Current!;
        Assert.Equal("P1",At(Start).Route?.RouteId);
        Move(1,3,FlightMilestoneKind.PushbackStarted);
        Assert.Equal(first with { Phase = FlightPhase.Pushback },core.Current);
        Assert.Equal("P1",At(new(0,.0001)).Route?.RouteId);
        Move(2,0,FlightMilestoneKind.PushbackStopped);
        Assert.Equal(ClearanceStatus.Active,core.Current!.Status);
        Assert.True(core.TryComplete(1,Context,now));
        Assert.False(core.TryIssue(2,push,Context,now));
        Assert.True(core.TryIssue(2,taxi,Context,now));
        Assert.True(core.TryReadback(2,Identity.Callsign,taxi,Context,now));
        var second = core.Current!;
        Assert.Equal("A2",At(Mid).Route?.RouteId);
        Move(3,6,FlightMilestoneKind.TaxiOutStarted);
        Assert.Equal(second with { Phase = FlightPhase.TaxiOut },core.Current);
        Assert.Equal("A2",At(new(0,.0011)).Route?.RouteId);
        Move(4,0,FlightMilestoneKind.HoldingPoint);
        Assert.Equal("HOLD_SHORT_STOP",At(Hold).Guidance.Alerts.Single().Code);
        Assert.Equal(ClearanceStatus.Active,core.Current!.Status);
        Assert.False(host.Offer(ControllerPosition.Tower,now));
        Assert.True(core.TryComplete(2,Context,now));
        Assert.True(host.Offer(ControllerPosition.Tower,now));
    }

    [Theory]
    [InlineData(FlightPhase.AtStand, "P1", FlightMilestoneKind.PushbackStopped)]
    [InlineData(FlightPhase.TaxiOut, "A1", FlightMilestoneKind.HoldingPoint)]
    [InlineData(FlightPhase.TaxiIn, "I1", FlightMilestoneKind.StandReached)]
    public void GroundFinishRequiresIndependentEndpointAfterReadbackAndMotion(
        FlightPhase phase, string route, FlightMilestoneKind endpoint)
    {
        var s = new Scenario(phase);
        var airport = phase == FlightPhase.TaxiIn ? "DEST" : "TEST";
        s.Issue(1, new(phase == FlightPhase.AtStand ? ClearanceKind.Pushback : ClearanceKind.Taxi, route));
        void Denied()
        {
            var active = s.Core.Current;
            Assert.False(s.Core.TryComplete(1, s.Evidence, s.Sample.At));
            Assert.Equal(ClearanceFailure.InsufficientEvidence, s.Core.Failure);
            Assert.Same(active, s.Core.Current);
            Assert.True(s.Core.BlocksHandoff);
        }
        void Observe(long seq, FlightMilestoneKind kind, string at, string? runway = null)
        {
            var now = s.Sample.At;
            Assert.NotNull(s.Host.Observe(new(Identity, seq, s.Session.Inputs.Observe(now), kind, at, runway),
                now, Language.InternationalEnglish));
        }

        Denied(); // Acknowledgment is not execution.
        s.Publish(T.AddSeconds(1));
        Observe(1, endpoint, airport);
        Denied(); // An endpoint without post-readback movement is not sufficient.
        s.Publish(T.AddSeconds(2), 4);
        if (phase == FlightPhase.AtStand) Observe(2, FlightMilestoneKind.PushbackStarted, airport);
        Denied();
        s.Publish(T.AddSeconds(3));
        if (phase != FlightPhase.TaxiIn)
            s.Host.Receive(phase == FlightPhase.AtStand ? "pushback complete" : "at holding point",
                Language.InternationalEnglish, s.Sample.At);
        Denied(); // Stopped telemetry and a radio report cannot prove location.
        Observe(3, endpoint, "XXXX");
        Denied();
        s.Publish(T.AddSeconds(4));
        Observe(4, endpoint, airport, "17L");
        Denied();
        s.Publish(T.AddSeconds(5));
        Observe(5, endpoint, airport);
        Assert.Equal(ClearanceStatus.Active, s.Core.Current!.Status); // Never auto-complete.
        s.Publish(T.AddSeconds(6));
        Assert.True(s.Core.TryComplete(1, s.Evidence, s.Sample.At));
        Assert.Equal(ClearanceStatus.Completed, s.Core.Current.Status);
    }

    [Theory]
    [InlineData("motion")]
    [InlineData("expired-stop")]
    [InlineData("replaced")]
    [InlineData("binding")]
    [InlineData("wrong-event")]
    public void PreviousStopCannotBeReusedToCompleteTaxiIn(string fault)
    {
        var s = new Scenario(FlightPhase.TaxiIn);
        var instruction = new ClearanceInstruction(ClearanceKind.Taxi, "I1");
        s.Issue(1, instruction);
        s.Publish(T.AddSeconds(1), 6);
        var now = T.AddSeconds(2);
        s.Publish(now);
        var kind = fault == "wrong-event" ? FlightMilestoneKind.HoldingPoint : FlightMilestoneKind.StandReached;
        Assert.NotNull(s.Host.Observe(new(Identity, 1, s.Session.Inputs.Observe(now), kind, "DEST"),
            now, Language.InternationalEnglish));
        if (fault == "motion") s.Publish(T.AddSeconds(3), 3); // Between controller polls.
        if (fault == "binding")
        {
            s.Session.Inputs.Publish(FlightSource.AircraftAdapter, s.Sample, now);
            s.Session.Inputs.Publish(FlightSource.AircraftAdapter, null, now);
        }
        if (fault == "replaced")
        {
            Assert.True(s.Core.TryCancel(1, now));
            Assert.True(s.Core.TryIssue(2, instruction, s.Evidence, now));
            Assert.True(s.Core.TryReadback(2, Identity.Callsign, instruction, s.Evidence, now));
        }
        s.Publish(T.AddSeconds(fault == "expired-stop" ? 6 : 4));
        Assert.False(s.Core.TryComplete(s.Core.Current!.Id, s.Evidence, s.Sample.At));
        Assert.Equal(ClearanceFailure.InsufficientEvidence, s.Core.Failure);
        Assert.Equal(ClearanceStatus.Active, s.Core.Current.Status);
    }

    [Theory]
    [InlineData("report")]
    [InlineData("pending")]
    [InlineData("wrong-airport")]
    [InlineData("runway")]
    [InlineData("source")]
    [InlineData("old-sample")]
    [InlineData("route-withdrawn")]
    [InlineData("expired")]
    public void UnverifiedPushbackStartCannotCarryPermission(string fault)
    {
        var s = new Scenario(FlightPhase.AtStand);
        var push = new ClearanceInstruction(ClearanceKind.Pushback,"P1");
        Assert.True(s.Core.TryIssue(1,push,Context,T));
        if (fault != "pending") Assert.True(s.Core.TryReadback(1,Identity.Callsign,push,Context,T));
        if (fault == "route-withdrawn") s.R.Allowed.Clear();
        var now = T.AddSeconds(fault == "expired" ? 120 : fault == "old-sample" ? 5 : 1);
        s.Publish(fault == "old-sample" ? T.AddSeconds(1) : now,3,fault == "source" ? 2 : 1);
        if (fault == "report") s.Host.Receive("pushing back",Language.InternationalEnglish,now);
        else s.Host.Observe(new(Identity,1,s.Session.Inputs.Observe(now),FlightMilestoneKind.PushbackStarted,
            fault == "wrong-airport" ? "DEST" : "TEST",fault == "runway" ? "17L" : null),now,Language.InternationalEnglish);
        Assert.Equal(FlightPhase.Pushback,s.Session.Phase);
        Assert.Equal(fault == "expired" ? ClearanceStatus.Expired : ClearanceStatus.Interrupted,s.Core.Current!.Status);
        Assert.Null(s.At(Start,now).Route);
    }

    [Fact]
    public void ReportedPushbackStopCannotSubstituteForIndependentSimulatorStop()
    {
        var s = new Scenario(FlightPhase.Pushback);
        s.Host.Receive("pushback complete",Language.InternationalEnglish,T);
        Assert.True(s.Session.Capture(T).PushbackComplete);
        s.Issue(1,Taxi);
        var t = T.AddSeconds(1);
        s.Publish(t,5);
        s.Host.Observe(new(Identity,1,s.Session.Inputs.Observe(t),FlightMilestoneKind.TaxiOutStarted,"TEST"),
            t,Language.InternationalEnglish);
        Assert.Equal(FlightPhase.TaxiOut,s.Session.Phase);
        Assert.Equal(ClearanceStatus.Interrupted,s.Core.Current!.Status);
    }

    [Fact]
    public void AssignCancelReplaceRequiresNewIdentityAndReadback()
    {
        var s=new Scenario();
        SimulationFrame Frame()=>new(s.Session.Capture(T),new(),s.Session.Inputs.Observe(T),s.Host.Handoffs.Owner,
            null,s.Host.Handoffs.Id,null,s.Core.Current,true,null);
        var candidate=GroundOperations.Assign(s.R.Data,Frame(),1,Taxi,Context);
        Assert.NotNull(candidate);
        Assert.True(s.Core.TryIssue(candidate.Id,candidate.Instruction,candidate.Context,T));
        Assert.Null(s.At(Start).Route);
        Assert.True(s.Core.TryReadback(1,Identity.Callsign,Taxi,Context,T));
        Assert.Equal("A1",s.At(Start).Route?.RouteId);
        Assert.Null(GroundOperations.Assign(s.R.Data,Frame(),2,Taxi,Context));
        Assert.Null(GroundOperations.Revoke(Frame(),2));
        var cancel=GroundOperations.Revoke(Frame(),1);
        Assert.NotNull(cancel);
        Assert.True(s.Core.TryCancel(cancel.Id,T));
        Assert.Null(s.At(Start).Route);
        var changed = Taxi with { Route="A2" };
        Assert.False(s.Core.TryIssue(1,changed,Context,T));
        Assert.True(s.Core.TryIssue(2,changed,Context,T));
        Assert.False(s.Core.TryReadback(2,Identity.Callsign,Taxi,Context,T));
        Assert.Null(s.At(Mid).Route);
        Assert.True(s.Core.TryReadback(2,Identity.Callsign,changed,Context,T));
        Assert.Equal("A2",s.At(Mid).Route!.RouteId);
    }

    [Theory]
    [InlineData("hold")]
    [InlineData("fence")]
    [InlineData("runway")]
    [InlineData("late")]
    [InlineData("teleport")]
    [InlineData("source")]
    [InlineData("change-source")]
    [InlineData("reload")]
    [InlineData("review")]
    [InlineData("stale")]
    [InlineData("disconnect")]
    public void UnsafeMovementWithdrawsArrowsWithoutCreatingPermission(string fault)
    {
        var s = new Scenario();
        s.Issue(1,Taxi);
        Assert.NotNull(s.At(Start).Route);
        var t=T.AddSeconds(1);
        s.Publish(t);
        var scene = fault switch
        {
            "hold"=>s.At(Hold),
            "fence"=>s.At(new(.0001,.0005)),
            "runway"=>s.At(new(0,.0027)),
            "late"=>s.At(Start,T.AddSeconds(-1)),
            "teleport"=>s.At(new(0,.0018)),
            "source"=>s.Ground.Observe(s.Sample with {},new(Start,90,0,true,t),t),
            "reload"=>Reload(),
            "change-source"=>NewSource(),
            "review"=>RevokeReview(),
            "stale"=>s.At(Start,T.AddSeconds(5)),
            _=>s.Ground.Observe(null,null,t)
        };
        Assert.Null(scene.Route);
        Assert.False(scene.Guidance.GuidanceAvailable);
        Assert.Null(scene.Guidance.NextInstruction);
        Assert.Equal(1,s.Core.Current!.Id);
        if (fault=="hold") Assert.Equal("HOLD_SHORT_STOP",scene.Guidance.Alerts.Single().Code);
        if (fault=="fence") Assert.Equal("RESTRICTED_AREA",scene.Guidance.Alerts.Single().Code);
        if (fault=="runway") Assert.Equal("RUNWAY",scene.Guidance.Alerts.Single().Code);

        GroundScene NewSource()
        {
            s.Publish(t.AddMilliseconds(10),generation:2);
            return s.At(Start);
        }
        GroundScene Reload()
        {
            Assert.True(s.R.Data.Activate(s.R.Review(Fixture("V2")),t));
            return s.At(Start);
        }
        GroundScene RevokeReview()
        {
            s.R.Allowed.Clear();
            return s.At(Start);
        }
    }

    [Theory]
    [InlineData(FlightPhase.AtStand,"P1")]
    [InlineData(FlightPhase.TaxiIn,"I1")]
    public void ApprovedStandAndPushbackTerminateWithoutGrantingNextAction(FlightPhase phase,string path)
    {
        var s=new Scenario(phase);
        s.Issue(1,new(phase==FlightPhase.AtStand?ClearanceKind.Pushback:ClearanceKind.Taxi,path));
        Assert.Equal(path,s.At(path=="P1"?Start:Mid).Route?.RouteId);
        s.Publish(T.AddSeconds(1));
        var settled=s.At(path=="P1"?Mid:Start);
        Assert.Null(settled.Route);
        Assert.Equal("END",settled.Guidance.Alerts.Single().Code);
        Assert.Equal(ClearanceStatus.Active,s.Core.Current!.Status);
    }

    [Theory]
    [InlineData(ClearanceKind.Cross)]
    [InlineData(ClearanceKind.Takeoff)]
    public void TowerRequiresReservationAndReadbackThenShowsOccupancyWithoutGroundGuidance(ClearanceKind kind)
    {
        var s = new Scenario(tower:true);
        Assert.True(s.Host.Runway.Publish(new(Context,T,T,false),T));
        Assert.True(s.Core.TryIssueRunway(1,kind,"17L",s.Host.Runway,T));
        Assert.Null(s.At(Hold).TowerAction);
        Assert.True(s.Core.TryReadback(1,Identity.Callsign,new(kind,Runway:"17L"),Context,T));
        var reserved = s.At(Hold);
        Assert.Equal(kind,reserved.TowerAction);
        Assert.Equal(RunwayStatus.Reserved,reserved.TowerStatus);
        Assert.Null(reserved.Route);
        var t=T.AddSeconds(1);
        s.Publish(t,10);
        s.Host.Observe(new(Identity,1,s.Session.Inputs.Observe(t),
            kind==ClearanceKind.Cross ? FlightMilestoneKind.CrossingStarted : FlightMilestoneKind.TakeoffRoll,
            "TEST","17L"),t,Language.InternationalEnglish);
        var occupied=s.At(new(0,.0027));
        Assert.Equal(RunwayStatus.Occupied,occupied.TowerStatus);
        Assert.Null(occupied.Route);
        Assert.True(s.Core.TryCancel(1,t));
        Assert.Null(s.At(new(0,.0027)).TowerAction);
        Assert.Equal(RunwayStatus.Occupied,s.Host.Runway.Inspect("TEST","35R",t));
    }
}
