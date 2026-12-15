namespace ATCX.Core.Continuity;

public static class FlightStreamComparison
{
    // Two live observations can share a simulator revision and even a sample
    // after a backup attaches and detaches. Keep the mailbox token private.
    public static bool SharesStreamWith(this FlightObservation observation, FlightObservation? other) =>
        observation.Binding is not null && other is not null && ReferenceEquals(observation.Binding, other.Binding) &&
        observation.Mode == other.Mode && observation.SourceRevision == other.SourceRevision;
}
