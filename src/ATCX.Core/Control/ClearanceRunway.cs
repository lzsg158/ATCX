using ATCX.Core.Continuity;
using ATCX.Core.Engine;

namespace ATCX.Core.Control;

public sealed partial class ClearanceSession
{
    /// <summary>Only a typed runway operation, never a taxi/arrival advisory or pilot report,
    /// can request a runway reservation. All three still need exact pilot readback.</summary>
    public bool TryIssueRunway(long id, ClearanceKind kind, string runway, RunwaySafetyGate gate,
        DateTimeOffset now)
    {
        if (kind is not (ClearanceKind.Cross or ClearanceKind.Takeoff or ClearanceKind.Land))
            return Deny(ClearanceFailure.InvalidParameters);

        var airport = flight.Phase is FlightPhase.Final or FlightPhase.TaxiIn
            ? Flight.Destination : Flight.Origin;
        var lease = gate?.Prepare(airport, runway, kind == ClearanceKind.Cross, now);
        if (lease is null) return Deny(ClearanceFailure.RunwayNotReserved);

        // IssueCore/Advance also check owner, phase, on-ground/airborne telemetry, handoff
        // and expiry. Check the existing continuity checkpoint; don't infer holding from taxi.
        bool Ready(DateTimeOffset at)
        {
            try
            {
                var checkpoint = flight.Capture(at);
                return kind != ClearanceKind.Takeoff || (checkpoint.AtHoldingPoint &&
                    flight.Inputs.Observe(at).Sample is { OnGround: true, GroundSpeedKnots: <= 1 });
            }
            catch (ArgumentOutOfRangeException) { return false; } // event predates the flight
        }

        return IssueCore(id, new ClearanceInstruction(kind, Runway: runway), lease.Context, now,
            () => Ready(now) && lease.Reserve(), at => Ready(at) && lease.Validate(at), lease.Release);
    }
}
