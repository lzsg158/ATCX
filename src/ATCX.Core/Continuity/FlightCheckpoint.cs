using ATCX.Core.Control;

namespace ATCX.Core.Continuity;

/// <summary>Session-local state only. Audit trail only; no live positions, permissions, navigation records or training targets.</summary>
public sealed class FlightCheckpoint
{
    internal FlightCheckpoint(FlightIdentity flight, FlightPhase phase, DateTimeOffset at,
        bool holding, bool unable, bool missed, bool holdingPoint, bool pushbackComplete,
        DateTimeOffset? lastGoAroundAt, AltitudeJournal history)
    {
        LastGoAroundAt = lastGoAroundAt;
        AltitudeHistory = history;
        Flight = flight;
        Phase = phase;
        CapturedAt = at;
        IsHolding = holding;
        Unable = unable;
        InGoAround = missed;
        AtHoldingPoint = holdingPoint;
        PushbackComplete = pushbackComplete;
    }

    internal AltitudeJournal AltitudeHistory { get; }
    public DateTimeOffset? LastGoAroundAt { get; }
    public FlightIdentity Flight { get; }
    public FlightPhase Phase { get; }
    public DateTimeOffset CapturedAt { get; }
    public bool IsHolding { get; }
    public bool Unable { get; }
    public bool InGoAround { get; }
    public bool AtHoldingPoint { get; }
    public bool PushbackComplete { get; }
}
