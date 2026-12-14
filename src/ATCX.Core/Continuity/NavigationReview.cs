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
        IReadOnlyList<ProcedureEvidence>? aircraftProcedures = null)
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
            procedures[kind] = match;
        }

        var routeIssue = evidence.MissingFix ||
            sequence.Status is RouteComparisonStatus.PartialMatch or RouteComparisonStatus.Mismatch ||
            identity.Status is RouteComparisonStatus.PartialMatch or RouteComparisonStatus.Mismatch ||
            procedures.Values.Any(x => x.Status is ProcedureComparisonStatus.PartialMatch or ProcedureComparisonStatus.Mismatch);
        return new(labels, sequence, identity, procedures, routeIssue || labels == NavigationMode.Mismatch,
            evidence with { MissingFix = routeIssue });
    }

    private static ProcedureEvidence[] ForKind(IReadOnlyList<ProcedureEvidence>? records, ProcedureKind kind) =>
        records?.Where(p => p is not null && p.Kind == kind).Take(2).ToArray() ?? [];
}
