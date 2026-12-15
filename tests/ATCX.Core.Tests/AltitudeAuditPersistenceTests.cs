using ATCX.Core.Control;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class AltitudeAuditPersistenceTests
{
    [Fact]
    public void WritesEveryAltitudeAuditTransitionAndRestoresHistoryOnly()
    {
        var flight = new ComplianceFlight();
        var snapshots = new List<byte[]>();
        flight.Session.AttachAltitudeAuditPersistence(bytes =>
        {
            snapshots.Add(bytes);
            return true;
        }, ComplianceFlight.Start);

        flight.Activate(ClearanceKind.Descend, 8000);

        Assert.Equal(2, snapshots.Count); // Issue and matching readback.
        var resumed = new ComplianceFlight();
        var resumedSnapshots = new List<byte[]>();
        resumed.Session.AttachAltitudeAuditPersistence(bytes =>
        {
            resumedSnapshots.Add(bytes);
            return true;
        }, ComplianceFlight.Start.AddSeconds(1));

        Assert.True(resumed.Session.TryRestoreAltitudeAudit(
            snapshots[^1], ComplianceFlight.Start.AddSeconds(1), confirmed: true));
        Assert.Null(resumed.Session.Current);
        Assert.Null(resumed.Session.GetVerifiedAltitude(ComplianceFlight.Start.AddSeconds(1)));
        Assert.Equal(1, resumed.Session.LastAltitudeId);
        Assert.Equal(AltitudeAction.Restart, resumed.Session.AltitudeAudit[^1].Action);
        Assert.Single(resumedSnapshots);
    }

    [Fact]
    public void FailedDurableWriteInterruptsPendingAltitudeClearanceAndFailsClosed()
    {
        var flight = new ComplianceFlight();
        flight.Session.AttachAltitudeAuditPersistence(_ => false, ComplianceFlight.Start);

        var instruction = new ClearanceInstruction(ClearanceKind.Descend, AltitudeFeet: 8000);
        Assert.False(flight.Session.TryIssue(1, instruction, flight.Context, ComplianceFlight.Start));
        Assert.True(flight.Session.AltitudeAuditPersistenceFaulted);
        Assert.Equal(ClearanceStatus.Interrupted, flight.Session.Current!.Status);
        Assert.Null(flight.Session.GetVerifiedAltitude(ComplianceFlight.Start));
    }

    [Fact]
    public void RetryingStorageNeverRevivesInterruptedPermitButAllowsANewInstruction()
    {
        var flight = new ComplianceFlight();
        var available = false;
        flight.Session.AttachAltitudeAuditPersistence(_ => available, ComplianceFlight.Start);

        var first = new ClearanceInstruction(ClearanceKind.Descend, AltitudeFeet: 8000);
        Assert.False(flight.Session.TryIssue(1, first, flight.Context, ComplianceFlight.Start));
        Assert.Equal(ClearanceStatus.Interrupted, flight.Session.Current!.Status);
        Assert.True(flight.Session.AltitudeAuditPersistenceFaulted);

        available = true;
        var recoveredAt = ComplianceFlight.Start.AddSeconds(1);
        Assert.True(flight.Session.RetryAltitudeAuditPersistence(recoveredAt));
        Assert.Null(flight.Session.GetVerifiedAltitude(recoveredAt));
        Assert.Equal(ClearanceStatus.Interrupted, flight.Session.Current!.Status);

        flight.Frame(1, 12000);
        var replacement = new ClearanceInstruction(ClearanceKind.Descend, AltitudeFeet: 7000);
        Assert.True(flight.Session.TryIssue(2, replacement, flight.Context, recoveredAt));
        Assert.Equal(ClearanceStatus.AwaitingReadback, flight.Session.Current!.Status);
        Assert.Equal(2, flight.Session.LastAltitudeId);
    }
}
