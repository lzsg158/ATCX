namespace ATCX.Core.Continuity;

/// <summary>Independent diagnostic dimensions. Even agreement across all inputs never authorizes a procedure.</summary>
public sealed record NavigationReview(
    NavigationMode Labels,
    RouteComparisonResult Sequence,
    RouteIdentityComparisonResult Identity,
    IReadOnlyDictionary<ProcedureKind, ProcedureComparisonResult> Procedures,
    bool HasConflict,
    NavigationEvidence Evidence)
{
    public static NavigationReview Compare(
        FlightIdentity flight,
        FlightPlanImportResult? plan,
        string? aircraftCycle,
        IReadOnlyList<RouteFixEvidence>? aircraftFixes,
        IReadOnlyList<ProcedureEvidence>? planProcedures = null,
        IReadOnlyList<ProcedureEvidence>? aircraftProcedures = null,
        DateTimeOffset? now = null, DateTimeOffset? captured = null)
    {
        var imported = plan is { IsValid: true } ? plan.Navigation : new NavigationEvidence();
        var evidence = imported with { AircraftCycle = aircraftCycle?.Trim() };
        var labels = (evidence with { MissingFix = false }).Compare(flight);
        var sequence = RouteCompatibility.Compare(plan, aircraftFixes?.Select(f => f?.Ident ?? ""));
        var identity = RouteIdentityCompatibility.Compare(plan, aircraftFixes);

        var procedures = new Dictionary<ProcedureKind, ProcedureComparisonResult>();
        var selections = new List<ProcedureEvidence>(6);
        foreach (var kind in new[] { ProcedureKind.Sid, ProcedureKind.Star, ProcedureKind.Approach })
        {
            var planned = ForKind(planProcedures, kind);
            var onboard = ForKind(aircraftProcedures, kind);
            if (planned.Length > 1 || onboard.Length > 1)
            {
                procedures[kind] = new(ProcedureComparisonStatus.Mismatch,
                    "More than one active selection for this procedure kind.", ["Ambiguous procedure selection."]);
                continue;
            }

            selections.AddRange(planned);
            selections.AddRange(onboard);
            var left = planned.FirstOrDefault();
            var right = onboard.FirstOrDefault();
            var match = ProcedureCompatibility.Compare(left, right);
            // Two identical stale procedure labels can still disagree with the parent plans.
            if (match.Status == ProcedureComparisonStatus.MatchingLabelsOnly &&
                (!ProcedureCompatibility.Same(left?.NavigationCycle, evidence.PlanCycle) ||
                 !ProcedureCompatibility.Same(right?.NavigationCycle, evidence.AircraftCycle)))
                match = new(ProcedureComparisonStatus.PartialMatch,
                    "Procedure cycles cannot be reconciled with both route snapshots.",
                    ["Check plan and aircraft navigation cycles."]);
            if (match.Status == ProcedureComparisonStatus.MatchingLabelsOnly &&
                (left?.Detail is not null || right?.Detail is not null))
                match = labels == NavigationMode.MatchingLabels && sequence.Status == RouteComparisonStatus.Matching &&
                    identity.Status == RouteComparisonStatus.Matching
                    ? ProcedureLegReview.Check(match, flight, left!, right!, plan, aircraftFixes, now, captured)
                    : new(ProcedureComparisonStatus.PartialMatch, "Parent route unverified.", ["Check route."]);
            procedures[kind] = match;
        }

        var identityConflict = plan is { IsValid: true } &&
            ((!string.IsNullOrWhiteSpace(plan.Callsign) && !ProcedureCompatibility.Same(plan.Callsign, flight.Callsign)) ||
             (!string.IsNullOrWhiteSpace(plan.Aircraft) && !ProcedureCompatibility.Same(plan.Aircraft, flight.Aircraft)));
        var routeIssue = identityConflict || evidence.MissingFix ||
            sequence.Status is RouteComparisonStatus.PartialMatch or RouteComparisonStatus.Mismatch ||
            identity.Status is RouteComparisonStatus.PartialMatch or RouteComparisonStatus.Mismatch ||
            procedures.Values.Any(x => x.Status is ProcedureComparisonStatus.PartialMatch or ProcedureComparisonStatus.Mismatch) ||
            !ConsistentChain(plan, selections, procedures);
        if (routeIssue) WithdrawHandoffs(procedures);
        return new(labels, sequence, identity, procedures, routeIssue || labels == NavigationMode.Mismatch,
            evidence with { MissingFix = routeIssue });
    }

    // Selections are grouped in flight order, regardless of either source's array order.
    private static bool ConsistentChain(FlightPlanImportResult? plan, List<ProcedureEvidence> selections,
        IReadOnlyDictionary<ProcedureKind, ProcedureComparisonResult> procedures)
    {
        var departure = plan?.DepartureRunway;
        var arrival = plan?.ArrivalRunway;
        bool? synthetic = null;
        for (var i = 0; i < selections.Count; i++)
        {
            var current = selections[i];
            // Even a one-sided label can contradict the OFP or another arrival selection.
            if (!string.IsNullOrWhiteSpace(current.Runway))
            {
                ref var expected = ref (current.Kind == ProcedureKind.Sid ? ref departure : ref arrival);
                if (!string.IsNullOrWhiteSpace(expected) && !ProcedureCompatibility.SameRunway(expected, current.Runway))
                    return false;
                expected = current.Runway;
            }
            if (current.Detail is not { } detail) continue;
            synthetic ??= detail.IsSynthetic;
            if (synthetic != detail.IsSynthetic) return false;

            // Only complete, individually route-bound pairs have validated leg arrays and offsets.
            if (procedures[current.Kind].Handoff is null) continue;
            for (var j = 0; j < i; j++)
            {
                var earlier = selections[j];
                if (earlier.Kind == current.Kind || procedures[earlier.Kind].Handoff is null) continue;
                if (!OrderedAndCompatible(earlier.Detail!, detail)) return false;
            }
        }
        return true;
    }

    private static bool OrderedAndCompatible(ProcedureDetail earlier, ProcedureDetail later)
    {
        var end = earlier.RouteStart + earlier.Legs.Length;
        if (earlier.RouteStart > later.RouteStart || end > later.RouteStart + later.Legs.Length)
            return false;

        // Shared fixes are allowed. Tolerance against a common route point isn't transitive;
        // compare each side's coordinates directly, without interpreting restriction strings.
        for (var index = later.RouteStart; index < end; index++)
        {
            var a = earlier.Legs[index - earlier.RouteStart].Fix;
            var b = later.Legs[index - later.RouteStart].Fix;
            if (NavigationFixIdentity.Compare(a, b).Status != FixIdentityStatus.VerifiedSame)
                return false;
        }
        return true;
    }

    internal static void WithdrawHandoffs(Dictionary<ProcedureKind, ProcedureComparisonResult> procedures)
    {
        foreach (var pair in procedures.Where(x => x.Value.Handoff is not null).ToArray())
            procedures[pair.Key] = new(ProcedureComparisonStatus.PartialMatch,
                "Conflicting navigation evidence.", ["Reconcile all selections."]);
    }

    private static ProcedureEvidence[] ForKind(IReadOnlyList<ProcedureEvidence>? records, ProcedureKind kind) =>
        records?.Where(p => p is not null && p.Kind == kind).Take(2).ToArray() ?? [];
}
