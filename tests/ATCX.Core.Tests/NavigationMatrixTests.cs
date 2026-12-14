using ATCX.Core.Continuity;
using Xunit;

namespace ATCX.Core.Tests;

public class NavigationMatrixTests
{
    private static readonly FlightIdentity Flight = new("ZBAD","ZSJN","CCA1234","A320");
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    [Theory]
    [InlineData("2612","2612",CompatibilityStatus.LabelsOnly,CycleRelation.SameAsReference)]
    [InlineData("2001","2001",CompatibilityStatus.LabelsOnly,CycleRelation.Older)]
    [InlineData("2001","2612",CompatibilityStatus.MixedCycles,CycleRelation.PlanOlder)]
    [InlineData("2612","2001",CompatibilityStatus.MixedCycles,CycleRelation.AircraftOlder)]
    [InlineData(null,null,CompatibilityStatus.Missing,CycleRelation.Unknown)]
    [InlineData("2612",null,CompatibilityStatus.Partial,CycleRelation.Unknown)]
    [InlineData("2612","2614",CompatibilityStatus.Partial,CycleRelation.Unknown)]
    [InlineData(null,"2612",CompatibilityStatus.Partial,CycleRelation.Unknown)]
    public void CycleMatrixAlwaysProvidesRecovery(string? planCycle, string? onboard,
        CompatibilityStatus status, CycleRelation relation)
    {
        var plan = FlightPlanCompatibility.Parse("{}") with { Navigation = new("ZBAD","ZSJN",planCycle) };
        var result = NavigationCompatibility.Assess(Flight, plan, null, onboard, false, Now,
            TrackingMode.PilotReports, "2612");
        Assert.Equal(status, result.Status);
        Assert.Equal(relation, result.Cycles);
        Assert.Contains("人工报告", result.NextAction);
        Assert.False(result.Capabilities.HasFlag(NavigationCapabilities.Telemetry));
        Assert.False(result.Capabilities.HasFlag(NavigationCapabilities.InspectLegs));
        Assert.Equal(onboard is null ? NavigationSource.Unknown : NavigationSource.PilotReport, result.AircraftCycleSource);
    }

    [Fact]
    public void ExpiryConflictAndSameCycleReplacementChangeTheEvidence()
    {
        var plan = FlightPlanCompatibility.Parse("""
            {"origin":{"icao":"ZBAD"},"destination":{"icao":"ZSJN"},"params":{"airac":"2001"},
             "navlog":[{"ident":"T1","lat":1,"lon":2}]}
            """);
        var snapshot = new NavigationSnapshot(Flight, Now, "2001", [new("T1",1,2)], null, null);
        NavigationCompatibility Check(NavigationSnapshot data, long version = 1) =>
            NavigationCompatibility.Assess(Flight, plan, data, null, false, Now, TrackingMode.Simulator,
                planRevision: version);
        var good = Check(snapshot);
        Assert.Equal(CompatibilityStatus.MatchingRoute, good.Status);
        Assert.Equal(CycleRelation.Unknown, good.Cycles);
        Assert.NotEqual(good.Review.Evidence, Check(snapshot,2).Review.Evidence);
        Assert.Equal(CompatibilityStatus.Partial, Check(snapshot with { CapturedUtc = Now.AddMinutes(-16) }).Status);
        Assert.Equal(CompatibilityStatus.Conflict, Check(snapshot with { AircraftFixes = [new("T1",1,8)] }).Status);
    }
}
