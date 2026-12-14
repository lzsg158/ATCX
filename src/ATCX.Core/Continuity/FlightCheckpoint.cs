namespace ATCX.Core.Continuity;

/// <summary>Session-local state only. No positions, clearances, navigation records or training targets.</summary>
public sealed class FlightCheckpoint
{
    internal FlightCheckpoint(FlightIdentity flight, FlightPhase phase, DateTimeOffset at,
        bool holding, bool unable, bool missed, bool holdingPoint, bool pushbackComplete)
    {
        Flight = flight;
        Phase = phase;
        CapturedAt = at;
        IsHolding = holding;
        Unable = unable;
        InGoAround = missed;
        AtHoldingPoint = holdingPoint;
        PushbackComplete = pushbackComplete;
    }

    public FlightIdentity Flight { get; }
    public FlightPhase Phase { get; }
    public DateTimeOffset CapturedAt { get; }
    public bool IsHolding { get; }
    public bool Unable { get; }
    public bool InGoAround { get; }
    public bool AtHoldingPoint { get; }
    public bool PushbackComplete { get; }
}
