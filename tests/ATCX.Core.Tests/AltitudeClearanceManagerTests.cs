using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class AltitudeClearanceManagerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = Start.AddHours(2);

    private static AltitudeClearanceManager NewManager() => new();

    private static AltitudeClearance Issue(AltitudeClearanceManager manager) =>
        manager.Issue("CCA1234", "ACC", 35000, Start, End).Clearance!;

    [Fact]
    public void CreatesExplicitClearanceAndMakesItAvailableAsActive()
    {
        var manager = NewManager();
        var result = manager.Issue("CCA1234", "ACC", 35000, Start, End);
        Assert.True(result.Succeeded);
        Assert.Equal(1, result.Clearance!.Revision);
        Assert.Equal(35000, manager.GetActive("CCA1234", Start.AddMinutes(1))!.ClearedAltitudeFeet);
    }

    [Fact]
    public void RejectsParallelActiveClearanceForSameCallsign()
    {
        var manager = NewManager();
        Issue(manager);
        var result = manager.Issue("CCA1234", "APP", 9000, Start.AddMinutes(1), End);
        Assert.Equal(AltitudeClearanceOperationStatus.AlreadyActive, result.Status);
    }

    [Fact]
    public void AmendsClearanceAndIncrementsRevision()
    {
        var manager = NewManager();
        var original = Issue(manager);
        var result = manager.Amend(original.Id, 1, 11000, Start.AddMinutes(10));
        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Clearance!.Revision);
        Assert.Equal(11000, manager.GetActive("CCA1234", Start.AddMinutes(11))!.ClearedAltitudeFeet);
    }

    [Fact]
    public void RejectsAmendmentUsingStaleRevision()
    {
        var manager = NewManager();
        var original = Issue(manager);
        manager.Amend(original.Id, 1, 11000, Start.AddMinutes(10));
        var stale = manager.Amend(original.Id, 1, 9000, Start.AddMinutes(11));
        Assert.Equal(AltitudeClearanceOperationStatus.VersionConflict, stale.Status);
        Assert.Equal(11000, manager.GetActive("CCA1234", Start.AddMinutes(12))!.ClearedAltitudeFeet);
    }

    [Fact]
    public void RevokesClearanceAndRemovesItFromActiveLookup()
    {
        var manager = NewManager();
        var clearance = Issue(manager);
        var result = manager.Revoke(clearance.Id, 1, Start.AddMinutes(5));
        Assert.True(result.Succeeded);
        Assert.Equal(AltitudeClearanceState.Revoked, result.Clearance!.State);
        Assert.Null(manager.GetActive("CCA1234", Start.AddMinutes(6)));
    }

    [Fact]
    public void RejectsRevocationUsingStaleRevision()
    {
        var manager = NewManager();
        var clearance = Issue(manager);
        manager.Amend(clearance.Id, 1, 12000, Start.AddMinutes(5));
        var result = manager.Revoke(clearance.Id, 1, Start.AddMinutes(6));
        Assert.Equal(AltitudeClearanceOperationStatus.VersionConflict, result.Status);
        Assert.NotNull(manager.GetActive("CCA1234", Start.AddMinutes(7)));
    }

    [Fact]
    public void ExpiresClearanceAtExactExpiryInstant()
    {
        var manager = NewManager();
        Issue(manager);
        Assert.NotNull(manager.GetActive("CCA1234", End.AddTicks(-1)));
        Assert.Null(manager.GetActive("CCA1234", End));
        Assert.Contains(manager.GetHistory("CCA1234"), x => x.State == AltitudeClearanceState.Expired);
    }

    [Fact]
    public void ExpiredClearanceCannotBeAmendedOrRevoked()
    {
        var manager = NewManager();
        var clearance = Issue(manager);
        var amended = manager.Amend(clearance.Id, 1, 12000, End);
        Assert.Equal(AltitudeClearanceOperationStatus.NotActive, amended.Status);
        Assert.Equal(AltitudeClearanceState.Expired, amended.Clearance!.State);
    }

    [Fact]
    public void NewClearanceCanBeIssuedAfterPreviousOneExpires()
    {
        var manager = NewManager();
        Issue(manager);
        var next = manager.Issue("CCA1234", "APP", 9000, End, End.AddHours(1));
        Assert.True(next.Succeeded);
        Assert.Equal(1, next.Clearance!.Revision);
    }

    [Fact]
    public void PreservesClearanceHistoryAfterAmendmentAndRevocation()
    {
        var manager = NewManager();
        var clearance = Issue(manager);
        manager.Amend(clearance.Id, 1, 12000, Start.AddMinutes(5));
        manager.Revoke(clearance.Id, 2, Start.AddMinutes(10));
        var history = manager.GetHistory("CCA1234");
        Assert.Equal(3, history.Count);
        Assert.Equal(new[] { 1, 2, 3 }, history.Select(x => x.Revision));
        Assert.Equal(AltitudeClearanceState.Active, history[0].State);
        Assert.Equal(AltitudeClearanceState.Active, history[1].State);
        Assert.Equal(AltitudeClearanceState.Revoked, history[2].State);
    }

    [Theory]
    [InlineData("", "ACC", 35000d)]
    [InlineData("CCA1234", "", 35000d)]
    [InlineData("CCA1234", "ACC", double.NaN)]
    [InlineData("CCA1234", "ACC", 65000d)]
    public void RejectsInvalidClearanceInput(string callsign, string controller, double altitude)
    {
        var result = NewManager().Issue(callsign, controller, altitude, Start, End);
        Assert.Equal(AltitudeClearanceOperationStatus.InvalidInput, result.Status);
    }

    [Fact]
    public void RejectsNonUtcTimes()
    {
        var local = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.FromHours(8));
        var result = NewManager().Issue("CCA1234", "ACC", 35000, local, local.AddHours(1));
        Assert.Equal(AltitudeClearanceOperationStatus.InvalidInput, result.Status);
    }

    [Fact]
    public async Task ConcurrentAmendmentsWithSameRevisionAllowOnlyOneWinner()
    {
        var manager = NewManager();
        var clearance = Issue(manager);
        var time = Start.AddMinutes(5);
        var results = await Task.WhenAll(
            Task.Run(() => manager.Amend(clearance.Id, 1, 12000, time)),
            Task.Run(() => manager.Amend(clearance.Id, 1, 10000, time)));
        Assert.Single(results.Where(x => x.Status == AltitudeClearanceOperationStatus.Success));
        Assert.Single(results.Where(x => x.Status == AltitudeClearanceOperationStatus.VersionConflict));
    }

    [Fact]
    public void DoesNotReturnClearanceForUnknownCallsign()
    {
        Assert.Null(NewManager().GetActive("UNKNOWN", Start));
    }
}
