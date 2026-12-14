using ATCX.Core.Engine;

namespace ATCX.Core.Control;

public sealed partial class ClearanceSession
{
    private readonly RunwaySafetyGate.Session runwaySession = new();

    /// <summary>Bind once before physical entry; an unknown occupant cannot
    /// acquire a purported identity retroactively at shutdown.</summary>
    public bool BindRunwayRecovery(IRunwayExitProvider provider, RunwayActor actor, DateTimeOffset now) =>
        !IsLate(now) && sharedGate?.Bind(runwaySession, Flight, provider, actor, now) == true;

    /// <summary>Any abandoned hold, including unidentifiable ones at this gate.</summary>
    public bool RunwayRecoveryPending => sharedGate?.HasAbandoned == true;

    /// <summary>Poll only the pinned independent observer for this generation.
    /// True means at least one matching hold ended, not that a runway is clear.</summary>
    public bool TryRecoverRunway(DateTimeOffset now) =>
        !IsLate(now) && sharedGate?.Recover(runwaySession, now) == true;

    /// <summary>Terminal host disposal, not a temporary disconnect or a vacate.
    /// Seal physical holds even if the session is parked or the clock regressed.</summary>
    public void RetireRunwaySession(DateTimeOffset now)
    {
        if (runwaySession.Retired) return;
        if (lastEvent is { } last && now < last) now = last;
        Connected = false;
        // Finish may register an unverified touchdown from the final frame.
        try
        {
            if (Open) Finish(ClearanceStatus.Interrupted, now);
        }
        finally
        {
            if (sharedGate != null) sharedGate.Retire(runwaySession, now);
            else runwaySession.Retired = true;
        }
    }
}
