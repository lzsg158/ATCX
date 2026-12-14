using System.Text.Json;
using ATCX.Core.Continuity;
using ATCX.Core.Plans;
using Xunit;

namespace ATCX.Core.Tests;

public class PlanIdentityTests
{
    private const string Ofp = """
        {"origin":{"icao":"ZBAD","plan_rwy":"01"},"destination":{"icao":"ZSJN","plan_rwy":"02"},
         "atc":{"callsign":"CCA1234"},"aircraft":{"icao":"A320"},"params":{"airac":"2001"},
         "general":{"route":"TEST"},"navlog":[{"ident":"TEST","lat":1,"lon":2}]}
        """;
    private static readonly FlightIdentity Flight = new("ZBAD","ZSJN","CCA1234","A320");

    [Theory]
    [InlineData("CCA9999","A320")]
    [InlineData("CCA1234","B738")]
    public async Task IdentityOnlyEditsCannotReattributeImportedOrRestoredOFP(string callsign, string aircraft)
    {
        var original = PlanDraft.Import(Ofp);
        var selected = Flight with { Callsign = callsign, Aircraft = aircraft };
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var store = new PlanHistory(directory.FullName);
            var key = await store.SaveAsync(original);
            var restored = await store.RestoreAsync(key);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, key), JsonSerializer.Serialize(original));
            foreach (var draft in new[] { original, restored, await store.RestoreAsync(key) })
            {
                Assert.True(NavigationReview.Compare(selected, draft.Plan, "2001", null).HasConflict);
                var manual = draft.Edit(selected, draft.Route);
                Assert.True(manual.IsManual);
                Assert.Equal(callsign, manual.Plan.Callsign);
                Assert.Equal(aircraft, manual.Plan.Aircraft);
                Assert.Equal(new ImportedIdentity(FlightPlanFormat.JsonV2,"ZBAD","ZSJN","CCA1234","A320"), manual.DerivedFrom);
                Assert.False(manual.Plan.HasNavlog);
                Assert.Empty(manual.Plan.FixIdents);
                Assert.Null(manual.Plan.FixEvidence);
                Assert.Null(manual.Plan.DepartureRunway);
                Assert.Null(manual.Plan.ArrivalRunway);
                Assert.Null(manual.Plan.Navigation.PlanCycle);
                var saved = await store.RestoreAsync(await store.SaveAsync(manual));
                Assert.Equal(manual.DerivedFrom, saved.DerivedFrom);
                Assert.True(saved.Edit(Flight, saved.Route).IsManual);
                Assert.Equal("2001", draft.Plan.Navigation.PlanCycle);
                Assert.Same(draft, draft.Edit(Flight, " test "));
            }
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("CCA1234")]
    [InlineData("A320")]
    public void FillingUnknownIdentityDoesNotMakeItAnOfpDeclaration(string missing)
    {
        var draft = PlanDraft.Import(Ofp.Replace(missing, ""));
        Assert.True(draft.Edit(Flight, draft.Route).IsManual);
    }

    [Fact]
    public async Task FailedRefreshRetainsOriginalIdentityUntilExplicitReplacement()
    {
        var original = PlanDraft.Import(Ofp);
        var result = await new SimBriefReader().RefreshAsync(original, AccountKind.PilotId, "invalid");
        Assert.Equal(RefreshFailure.Account, result.Failure);
        Assert.Same(original, result.Draft);
        Assert.Same(original, result.Draft!.Edit(Flight with { Callsign = "cca1234", Aircraft = "a320" }, "TEST"));
        Assert.True(result.Draft.Edit(Flight with { Callsign = "OTHER" }, "TEST").IsManual);
    }
}
