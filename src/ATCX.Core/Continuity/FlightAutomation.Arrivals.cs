using ATCX.Core.Acc;

namespace ATCX.Core.Continuity;

public sealed partial class FlightAutomation
{
    private GoAroundResequencer? arrivals;

    /// <summary>
    /// Bind once per training session to an explicit provider track ID. The host
    /// publishes verified runway observations to Runway separately; providing an
    /// estimate does not overwrite Tower occupancy, clearance or reservation state.
    /// </summary>
    public bool TryBindArrivals(string ownTrackId, TimeSpan approachSpacing, TimeSpan runwaySpacing)
    {
        if (arrivals is not null || string.IsNullOrWhiteSpace(ownTrackId) ||
            approachSpacing <= TimeSpan.Zero || runwaySpacing <= TimeSpan.Zero ||
            Session.Flight.Destination is not { Length: 4 } airport || !airport.All(char.IsAsciiLetter))
            return false;
        arrivals = new(new(airport, approachSpacing, runwaySpacing, Runway), Session, ownTrackId);
        return true;
    }

    public bool AwaitingArrivalReentry => arrivals?.AwaitingReentry == true;

    /// <summary>
    /// Supply the complete verified arrival frame on the session event loop; pass
    /// null on loss. Nearby SimConnect objects and plan labels alone do not provide
    /// verified stream assignments, threshold estimates or runway availability.
    /// </summary>
    public ArrivalSequence EvaluateArrivals(ArrivalFrame? frame, DateTimeOffset now)
    {
        if (arrivals is null) return ArrivalSequence.Unavailable(ArrivalStatus.IncompleteTraffic);
        if (!InOrder(now)) return ArrivalSequence.Unavailable(ArrivalStatus.OutOfOrder);
        return arrivals.Evaluate(frame, now);
    }
}
