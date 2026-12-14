using ATCX.Core.Control;
using ATCX.Core.Domain;

namespace ATCX.Core.Continuity;

/// <summary>
/// Attribution supplied independently by the trusted simulation adapter, not
/// inferred from a callsign, flight phase, radio frequency or pending offer.
/// </summary>
public sealed record VerticalIssuer(ControllerPosition Seat, long SeatRevision, string? Sector, long SectorRevision);

public sealed partial class FlightAutomation
{
    // A live ACC altitude blocks handoff but must not suppress verification
    // of the *same* sector on each paired ownship update. A changed or missing
    // sector interrupts the old clearance before any offer can be accepted.
    private bool TrackingAccAltitude => Handoffs.Owner == ControllerPosition.Center &&
        Clearances.Current is { Status: ClearanceStatus.AwaitingReadback or ClearanceStatus.Active,
            Instruction.AltitudeFeet: not null };

    private bool VerticalOwnerValid(DateTimeOffset now)
    {
        if (now < lastEvent || !Clearances.Connected || Handoffs.IsPending || SectorTransferPending) return false;
        if (Handoffs.Owner != ControllerPosition.Center || sectors is null) return true;
        var live = Session.Inputs.Observe(now);
        return InAirspace && ActiveSector is not null && live.Mode == TrackingMode.Simulator &&
            live.Sample is { OnGround: false } && ReferenceEquals(live.Sample, sectorFrame) &&
            live.SourceRevision == sourceRevision;
    }

    internal VerticalIssuer? CurrentVerticalIssuer(DateTimeOffset now) =>
        VerticalOwnerValid(now) && Handoffs.Owner is ControllerPosition.Departure or
            ControllerPosition.Center or ControllerPosition.Approach
            ? new(Handoffs.Owner, Handoffs.Id, ActiveSector, ActiveSector is null ? 0 : SectorOfferId)
            : null;
}
