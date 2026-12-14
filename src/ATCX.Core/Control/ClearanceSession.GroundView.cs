using ATCX.Core.Continuity;

namespace ATCX.Core.Control;

public sealed partial class ClearanceSession
{
    // Read-only guard: a map refresh may occur between a source change and the
    // next flight-loop heartbeat. Never advance or cancel a clearance from a UI poll.
    internal bool MatchesGroundSource(FlightObservation frame, DateTimeOffset now) =>
        !IsLate(now) && frame.Sample is { OnGround: true } &&
        (frame.Mode, frame.SourceRevision) == observedSource;
}
