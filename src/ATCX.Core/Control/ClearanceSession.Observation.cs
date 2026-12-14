using ATCX.Core.Continuity;

namespace ATCX.Core.Control;

public sealed partial class ClearanceSession
{
    // The altitude monitor must read the actual session, not a second flight with a matching callsign.
    internal FlightContinuityEngine ObservedFlight => flight;
    internal bool IsLateObservation(DateTimeOffset now) => IsLate(now);
}
