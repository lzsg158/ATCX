using ATCX.Core.Continuity;

namespace ATCX.Core.Vertical;

/// <summary>
/// Point-in-time evidence from an independently reviewed route, not a list of upcoming fixes.
/// RouteRevision is an opaque host key covering the #17 plan and snapshot generations,
/// capture/source and both sides' procedure sources and revisions. The diagnostic
/// ProcedureEvidenceV1 handoff alone is never a verified crossing. Source and Revision
/// identify the independent constraint dataset. ObservedAt is the telemetry sample time.
/// </summary>
public sealed record ProcedureCrossingObservation(VerticalSimulationFrame Frame, DateTimeOffset ObservedAt,
    string RouteRevision, string Source, string Revision, RouteFixEvidence Fix, IReadOnlyList<ActiveProcedureLeg> Legs)
{
    // IReadOnlyList does not imply immutability. Don't retain caller-owned transition lists,
    // including those of the aircraft selection, across the independent verification callback.
    internal ProcedureCrossingObservation? Snapshot()
    {
        if (Frame is not { Phase: FlightPhase.Descent or FlightPhase.Approach or FlightPhase.Final,
                Observation: { Binding: not null, Sample: { OnGround: false } sample } } ||
            !sample.IsUsable(Frame.EvaluatedAt) || ObservedAt != sample.At ||
            string.IsNullOrWhiteSpace(RouteRevision) || string.IsNullOrWhiteSpace(Source) ||
            string.IsNullOrWhiteSpace(Revision) || Fix is null || Legs is not { Count: 1 or 2 })
            return null;

        var frozen = new ActiveProcedureLeg[Legs.Count];
        long? routeIndex = null;
        for (var i = 0; i < frozen.Length; i++)
        {
            var leg = Legs[i];
            if (leg?.RouteStart is not (>= 0) || string.IsNullOrWhiteSpace(leg.Transition) ||
                leg.Planned?.TransitionFixes is not { Count: > 0 and <= 256 } ||
                leg.Aircraft?.TransitionFixes is not { Count: > 0 and <= 256 })
                return null;
            var index = (long)leg.RouteStart.Value + leg.FixIndex;
            if (index > int.MaxValue || routeIndex.HasValue && routeIndex != index) return null;
            routeIndex = index;
            frozen[i] = leg with
            {
                Planned = leg.Planned with { TransitionFixes = leg.Planned.TransitionFixes.ToArray() },
                Aircraft = leg.Aircraft with { TransitionFixes = leg.Aircraft.TransitionFixes.ToArray() }
            };
        }
        return this with { Legs = frozen };
    }

    internal bool Matches(ProcedureCrossingObservation? other)
    {
        if (!ReferenceEquals(Frame, other?.Frame) || other.ObservedAt != ObservedAt ||
            other.RouteRevision != RouteRevision || other.Source != Source || other.Revision != Revision ||
            other.Fix != Fix || other.Legs?.Count != Legs.Count)
            return false;

        for (var i = 0; i < Legs.Count; i++)
        {
            var leg = Legs[i];
            var active = other.Legs[i];
            if (active is null || leg.FixIndex != active.FixIndex || leg.RouteStart != active.RouteStart ||
                leg.Transition != active.Transition || !ProcedureConstraints.Matches(leg.Planned, active.Planned) ||
                !ProcedureConstraints.Matches(leg.Aircraft, active.Aircraft))
                return false;
        }
        return true;
    }
}
