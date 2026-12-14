namespace ATCX.Core.Continuity;

public enum ProcedureKind { Sid, Star, Approach }
public enum ProcedureComparisonStatus { Unavailable, MatchingLabelsOnly, PartialMatch, Mismatch }

public sealed record ProcedureEvidence(
    ProcedureKind Kind,
    string? ProcedureIdent,
    string? Runway,
    string? NavigationCycle,
    IReadOnlyList<string> TransitionFixes);

public sealed record ProcedureComparisonResult(
    ProcedureComparisonStatus Status,
    string Summary,
    IReadOnlyList<string> Differences);

/// <summary>
/// Conservative comparison of procedure labels and transition fix identifiers.
/// Label agreement is not procedure validation; chart/database provenance and leg geometry
/// are required before any operational use.
/// </summary>
public static class ProcedureCompatibility
{
    public static ProcedureComparisonResult Compare(ProcedureEvidence? plan, ProcedureEvidence? aircraft)
    {
        if (plan is null || aircraft is null)
            return Unavailable("One or both procedure records are unavailable.");
        var differences = new List<string>();
        if (plan.Kind != aircraft.Kind) differences.Add("Procedure kind differs.");
        if (!Same(plan.ProcedureIdent, aircraft.ProcedureIdent)) differences.Add("Procedure identifier differs.");
        if (!SameRunway(plan.Runway, aircraft.Runway)) differences.Add("Runway assignment differs.");
        if (!Same(plan.NavigationCycle, aircraft.NavigationCycle)) differences.Add("Navigation cycle differs.");
        var transitions = RouteCompatibility.Compare(plan.TransitionFixes, aircraft.TransitionFixes);
        if (transitions.Status != RouteComparisonStatus.Matching)
            differences.Add("Transition fix sequence differs or is unavailable.");

        if (differences.Count > 0)
            return new(ProcedureComparisonStatus.PartialMatch,
                "Procedure evidence differs; manual chart and database verification required.", differences);
        return new(ProcedureComparisonStatus.MatchingLabelsOnly,
            "Procedure labels and transition identifiers match; procedure validity is not established.",
            Array.Empty<string>());
    }

    private static ProcedureComparisonResult Unavailable(string reason) =>
        new(ProcedureComparisonStatus.Unavailable, reason, Array.Empty<string>());

    private static bool Same(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
        string.Equals(Normalize(a), Normalize(b), StringComparison.Ordinal);

    private static bool SameRunway(string? a, string? b) =>
        Same(a?.Replace("RWY", "", StringComparison.OrdinalIgnoreCase),
            b?.Replace("RWY", "", StringComparison.OrdinalIgnoreCase));

    private static string Normalize(string value) =>
        new(value.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
}
