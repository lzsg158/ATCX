using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using Xunit;

namespace ATCX.Core.Tests;

public class SimulatorGenerationTests
{
    private static readonly DateTimeOffset T = DateTimeOffset.UnixEpoch;
    private static readonly FlightIdentity Flight = new("ZBAD","ZSJN","CCA1234","A320");
    private static readonly SimulatorSource A = new(1, "FENIX", "Fenix A320");
    private static readonly OperationalContext Context = new("ZBAD","01",true,false,true,true,true,
        AuthorityMode.AuthorizedSimulation);
    private static readonly ClearanceInstruction Route = new(ClearanceKind.Route, "TRAIN1");
    private static FlightSample Frame(int second, SimulatorSource? source) =>
        new(T.AddSeconds(second), true, 0, 0, 0) { Simulator = source };

    [Theory]
    [InlineData("aba")]
    [InlineData("same-title-new-instance")]
    [InlineData("configuration")]
    [InlineData("title-lost")]
    [InlineData("title-restored")]
    [InlineData("no-load-events")]
    [InlineData("silent")]
    [InlineData("legacy-silent")]
    [InlineData("observed-timeout")]
    [InlineData("same-time")]
    public void OldReadbackIsInterruptedEvenBetweenControllerPolls(string change)
    {
        var engine = new FlightContinuityEngine(Flight) { Navigation = new("ZBAD","ZSJN","2001","2001") };
        var host = new FlightAutomation(engine, _ => true);
        var inputs = engine.Inputs;
        var first = change switch
        {
            "title-restored" => A with { Title = null },
            "no-load-events" => A with { LoadEventsAvailable = false },
            "legacy-silent" => null,
            _ => A
        };
        void Send(FlightSample sample) => inputs.Publish(FlightSource.Simulator, sample, sample.At);
        Send(Frame(0, first));
        var revision = inputs.Observe(T).SourceRevision;
        Assert.True(host.Clearances.TryIssue(1, Route, Context, T));
        var next = Frame(1, A);
        switch (change)
        {
            case "aba":
                Send(Frame(1, A with { Title = "Other" }));
                next = Frame(2, A);
                break;
            case "same-title-new-instance": next = Frame(1, A with { Generation = 2 }); break;
            case "configuration": next = Frame(1, A with { Family = null }); break;
            case "title-lost": next = Frame(1, A with { Title = null }); break;
            case "no-load-events": next = Frame(1, first); break;
            case "observed-timeout":
                Assert.Equal(TrackingMode.PilotReports, inputs.Observe(T.AddSeconds(6)).Mode);
                next = Frame(7,A);
                break;
            case "silent":
            case "legacy-silent": next = Frame(6,first); break;
            case "same-time":
                Send(Frame(0, A with { Family = null }));
                Assert.Equal(TrackingMode.Conflicting, inputs.Observe(T).Mode);
                Send(Frame(0,A));
                Assert.Null(inputs.SimulatorState(T).Sample);
                break;
        }
        Send(next);
        var live = inputs.Observe(next.At);
        Assert.Same(next, live.Sample);
        Assert.NotEqual(revision, live.SourceRevision);
        Assert.False(host.Clearances.TryReadback(1, Flight.Callsign, Route, Context, next.At));
        Assert.Equal(ClearanceStatus.Interrupted, host.Clearances.Current!.Status);
        Assert.NotEmpty(host.Receive("收到", Language.ChineseMandarin, next.At).Message);
    }

    [Fact]
    public void CurrentGenerationSurvivesStaleCallbacksAndFiveSecondBoundary()
    {
        var inputs = new FlightInputs();
        var newer = A with { Generation = 2 };
        inputs.Publish(FlightSource.Simulator, Frame(0,newer), T);
        var revision = inputs.Observe(T).SourceRevision;
        var current = Frame(5,newer);
        inputs.Publish(FlightSource.Simulator, current, current.At);
        inputs.Publish(FlightSource.Simulator, Frame(6,A), T.AddSeconds(6));
        inputs.Publish(FlightSource.Simulator, Frame(4,newer with { Title = "Other" }), T.AddSeconds(6));
        var live = inputs.Observe(T.AddSeconds(6));
        Assert.Same(current, live.Sample);
        Assert.Equal(revision, live.SourceRevision);
    }

    [Fact]
    public void ReturningTitleDoesNotRestoreMilestoneOrReviewBinding()
    {
        var host = new FlightAutomation(new(Flight));
        var inputs = host.Session.Inputs;
        var before = Frame(0, A) with { GroundSpeedKnots = 5 };
        inputs.Publish(FlightSource.Simulator, before, T);
        var old = new FlightMilestone(Flight, 1, inputs.Observe(T), FlightMilestoneKind.PushbackStarted);
        inputs.Publish(FlightSource.Simulator, Frame(1,A with { Title = "Other" }), T.AddSeconds(1));
        var at = T.AddSeconds(2);
        inputs.Publish(FlightSource.Simulator, before with { At = at }, at);
        NavigationEvidence Evidence(long revision) => NavigationCompatibility.Assess(Flight, null, null,
            "2001", false, at, TrackingMode.Simulator, simulatorRevision: revision).Review.Evidence;
        Assert.NotEqual(Evidence(old.Observation.SourceRevision), Evidence(inputs.SimulatorState(at).Revision));
        Assert.Null(host.Observe(old, at, Language.InternationalEnglish));
        Assert.Equal(FlightPhase.AtStand, host.Session.Phase);
        Assert.Equal(FlightPhase.Pushback, host.Observe(old with { Observation = inputs.Observe(at) },
            at, Language.InternationalEnglish)!.Phase);
    }
}
