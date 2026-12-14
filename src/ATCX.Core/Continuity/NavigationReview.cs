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
        foreach (var kind in Enum.GetValues<ProcedureKind>())
        {
            var planned = ForKind(planProcedures, kind);
            var onboard = ForKind(aircraftProcedures, kind);
            if (planned.Length > 1 || onboard.Length > 1)
            {
                procedures[kind] = new(ProcedureComparisonStatus.Mismatch,
                    "More than one active selection for this procedure kind.", ["Ambiguous procedure selection."]);
                continue;
            }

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
        var arrivals = new[] { ProcedureKind.Star, ProcedureKind.Approach }
            .Select(kind => procedures[kind].Handoff).OfType<ProcedureEvidenceV1>().ToArray();
        var inconsistentArrivals = arrivals.Length == 2 &&
            (!ProcedureCompatibility.SameRunway(arrivals[0].Runway, arrivals[1].Runway) ||
             arrivals[0].RouteStart > arrivals[1].RouteStart ||
             arrivals[0].IsSynthetic != arrivals[1].IsSynthetic);
        var routeIssue = inconsistentArrivals || identityConflict || evidence.MissingFix ||
            sequence.Status is RouteComparisonStatus.PartialMatch or RouteComparisonStatus.Mismatch ||
            identity.Status is RouteComparisonStatus.PartialMatch or RouteComparisonStatus.Mismatch ||
            procedures.Values.Any(x => x.Status is ProcedureComparisonStatus.PartialMatch or ProcedureComparisonStatus.Mismatch);
        if (routeIssue) WithdrawHandoffs(procedures);
        return new(labels, sequence, identity, procedures, routeIssue || labels == NavigationMode.Mismatch,
            evidence with { MissingFix = routeIssue });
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
