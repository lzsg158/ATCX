using System.Text.RegularExpressions;

namespace ATCX.Core.Continuity;

public enum ProcedureKind { Sid, Star, Approach }
public enum ProcedureComparisonStatus { Unavailable, MatchingLabelsOnly, PartialMatch, Mismatch, MatchingLegEvidence }

public sealed record ProcedureEvidence(
    [property: System.Text.Json.Serialization.JsonRequired] ProcedureKind Kind,
    string? ProcedureIdent,
    string? Runway,
    string? NavigationCycle,
    IReadOnlyList<string> TransitionFixes)
{
    public ProcedureDetail? Detail { get; init; }
}

public sealed record ProcedureComparisonResult(
    ProcedureComparisonStatus Status,
    string Summary,
    IReadOnlyList<string> Differences)
{
    public ProcedureEvidenceV1? Handoff { get; init; }
}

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
        if (!Enum.IsDefined(plan.Kind) || plan.Kind != aircraft.Kind) differences.Add("Procedure kind differs.");
        if (!Same(plan.ProcedureIdent, aircraft.ProcedureIdent)) differences.Add("Procedure identifier differs.");
        if (!SameRunway(plan.Runway, aircraft.Runway)) differences.Add("Runway assignment differs.");
        if (!ValidCycle(plan.NavigationCycle) || !Same(plan.NavigationCycle, aircraft.NavigationCycle))
            differences.Add("Navigation cycle differs or is invalid.");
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

    internal static bool Same(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && a.Any(char.IsAsciiLetterOrDigit) && b is not null &&
        string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool ValidCycle(string? cycle) =>
        cycle is not null && Regex.IsMatch(cycle.Trim(), @"\A[0-9]{2}(0[1-9]|1[0-3])\z");

    internal static bool SameRunway(string? a, string? b)
    {
        static string? Label(string? value)
        {
            var label = value?.Trim().ToUpperInvariant();
            if (label is null) return null;
            if (label.StartsWith("RWY", StringComparison.Ordinal)) label = label[3..].Trim();
            return Regex.IsMatch(label, @"\A(0[1-9]|[12][0-9]|3[0-6])[LCR]?\z") ? label : null;
        }
        return Same(Label(a), Label(b));
    }
}
