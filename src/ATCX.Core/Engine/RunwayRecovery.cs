using ATCX.Core.Continuity;

namespace ATCX.Core.Engine;

/// <summary>Simulator-issued scenario generation and stable physical aircraft ID.
/// Never derive either from a callsign, route, model or the current window.</summary>
public sealed record RunwayActor(Guid ScenarioId, Guid AircraftId);

public sealed record RunwayRecoveryRequest(Guid OccupationId, RunwayActor Actor,
    Guid OriginSessionId, Guid TargetSessionId, string Airport, string Runway,
    DateTimeOffset OccupiedAt, DateTimeOffset RetiredAt);

/// <summary>A new independent observation of this aircraft physically outside this
/// strip, not a runway-clear flag. Preserve its original observation ID and time.</summary>
public sealed record RunwayExitEvidence(RunwayRecoveryRequest Request, Guid ObservationId,
    DateTimeOffset ObservedAt);

/// <summary>Dedicated trusted simulation adapter, pinned before entry and shared
/// across restarts of the flight window. Verify actor, scenario and strip against
/// independently tracked physical position. Return null on missing coverage,
/// ambiguous identity or absence of a new positive exit. Never echo a request
/// as proof, infer a departure from disappearance, or re-stamp an old event.</summary>
public interface IRunwayExitProvider
{
    RunwayExitEvidence? ObserveExit(RunwayRecoveryRequest request);
}

public sealed record RunwayRecoveryAudit(Guid OccupationId, RunwayActor? Actor,
    Guid OriginSessionId, Guid SessionId, string Airport, string Runway,
    DateTimeOffset At, Guid? ObservationId, DateTimeOffset? ObservedAt,
    string Reason, bool Recovered);

public sealed partial class RunwaySafetyGate
{
    internal sealed class Session
    {
        internal readonly Guid Id = Guid.NewGuid();
        internal bool Retired, Entered, Polling;
        internal IRunwayExitProvider? Provider;
        internal RunwayActor? Actor;
        internal FlightIdentity? Flight;
        internal DateTimeOffset BoundAt, LastEvent;
    }

    private sealed class Hold(State slot, Session owner, string airport, string runway, DateTimeOffset at)
    {
        public readonly Guid Id = Guid.NewGuid();
        public readonly State Slot = slot;
        public readonly Session Owner = owner;
        public readonly string Airport = airport, Runway = runway;
        public readonly DateTimeOffset OccupiedAt = at;
        public DateTimeOffset RetiredAt;
        public Session? Successor;
        public bool MissingLogged;
    }

    private readonly Dictionary<Guid, Hold> abandoned = new();
    private readonly HashSet<Guid> consumedExits = new();
    private readonly Queue<RunwayRecoveryAudit> audit = new();

    /// <summary>Bounded process-local history, not a list of unlock tokens.</summary>
    public IReadOnlyList<RunwayRecoveryAudit> RecoveryAudit
    {
        get { lock (sync) return audit.ToArray(); }
    }

    internal bool HasAbandoned
    {
        get { lock (sync) return abandoned.Count != 0; }
    }

    private void Log(Hold hold, Session session, DateTimeOffset at, string reason,
        RunwayExitEvidence? evidence = null, bool recovered = false)
    {
        if (audit.Count == 256) audit.Dequeue();
        audit.Enqueue(new(hold.Id, hold.Owner.Actor, hold.Owner.Id, session.Id,
            hold.Airport, hold.Runway, at, evidence?.ObservationId, evidence?.ObservedAt,
            reason, recovered));
    }

    internal bool Bind(Session session, FlightIdentity flight, IRunwayExitProvider provider,
        RunwayActor actor, DateTimeOffset now)
    {
        lock (sync)
        {
            if (session.Retired || session.Entered || session.Provider != null ||
                provider is null or ISimulationController || actor == null ||
                actor.ScenarioId == Guid.Empty || actor.AircraftId == Guid.Empty) return false;
            session.Provider = provider;
            session.Actor = actor;
            session.Flight = flight;
            session.BoundAt = session.LastEvent = now;

            // Only a subsequent generation may request proof. An earlier
            // in-flight poll cannot survive a newer matching session binding.
            foreach (var hold in abandoned.Values)
            {
                if (hold.RetiredAt > now || hold.Successor?.LastEvent > now ||
                    hold.Owner.BoundAt > hold.OccupiedAt ||
                    !ReferenceEquals(hold.Owner.Provider, provider) ||
                    hold.Owner.Actor != actor || hold.Owner.Flight != flight) continue;
                hold.Successor = session;
                hold.MissingLogged = false;
                Log(hold, session, now, "Successor bound; awaiting independent exit");
            }
            return true;
        }
    }

    internal void Retire(Session session, DateTimeOffset now)
    {
        lock (sync)
        {
            if (session.Retired) return;
            session.Retired = true; // invalidate every old Vacate closure before handing off
            if (now < session.LastEvent) now = session.LastEvent;
            session.LastEvent = now;
            foreach (var slot in strips.Values)
            foreach (var hold in slot.Occupants)
            {
                if (hold.Owner != session) continue;
                hold.RetiredAt = now < slot.LastEvent ? slot.LastEvent : now;
                abandoned.Add(hold.Id, hold);
                slot.Close(hold.RetiredAt);
                Log(hold, session, hold.RetiredAt, session.Actor == null
                    ? "No trusted actor at entry; locked" : "Session retired; locked");
            }
        }
    }

    internal bool Recover(Session session, DateTimeOffset now)
    {
        Hold[] pending;
        lock (sync)
        {
            if (session.Retired || session.Polling || session.Provider == null ||
                now <= session.BoundAt || now < session.LastEvent) return false;
            pending = abandoned.Values.Where(h => h.Successor == session).ToArray();
            session.LastEvent = now;
            session.Polling = true;
        }

        var recovered = false;
        try
        {
            foreach (var hold in pending)
            {
                var request = new RunwayRecoveryRequest(hold.Id, session.Actor!, hold.Owner.Id,
                    session.Id, hold.Airport, hold.Runway, hold.OccupiedAt, hold.RetiredAt);
                RunwayExitEvidence? exit;
                // Never invoke external code under the gate lock.
                try { exit = session.Provider.ObserveExit(request); }
                catch (Exception)
                {
                    lock (sync) Log(hold, session, now, "Exit observer unavailable");
                    continue;
                }
                lock (sync)
                {
                    if (exit == null)
                    {
                        if (hold.Successor == session && !hold.MissingLogged)
                        {
                            Log(hold, session, now, "No independent exit; locked");
                            hold.MissingLogged = true;
                        }
                        continue;
                    }
                    var slot = hold.Slot;
                    if (session.Retired || hold.Successor != session ||
                        !abandoned.ContainsKey(hold.Id) || !slot.Occupants.Contains(hold) ||
                        exit.Request != request || exit.ObservationId == Guid.Empty)
                        Log(hold, session, now, "Unmatched occupation, session or exit", exit);
                    else if (exit.ObservedAt > now)
                    {
                        // A future event cannot mature into proof by waiting. Do not
                        // advance the clock fence and poison unrelated fresh evidence.
                        consumedExits.Add(exit.ObservationId);
                        Log(hold, session, now, "Future exit quarantined", exit);
                    }
                    else if (exit.ObservedAt <= hold.RetiredAt || exit.ObservedAt <= session.BoundAt ||
                        exit.ObservedAt <= slot.ClosedThrough || exit.ObservedAt < slot.LastEvent ||
                        now - exit.ObservedAt > TimeSpan.FromSeconds(5))
                        Log(hold, session, now, "Exit outside observation window", exit);
                    else if (!consumedExits.Add(exit.ObservationId))
                        Log(hold, session, now, "Duplicate exit", exit);
                    else
                    {
                        abandoned.Remove(hold.Id);
                        slot.Occupants.Remove(hold);
                        slot.Close(now); // still require a fresh runway and traffic assessment
                        Log(hold, session, now, "Physical exit verified", exit, recovered: true);
                        recovered = true;
                    }
                }
            }
        }
        finally { lock (sync) session.Polling = false; }
        return recovered;
    }
}
