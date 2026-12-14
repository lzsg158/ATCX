namespace ATCX.Core.Continuity;

public enum RouteComparisonStatus
{
    Unavailable,
    Matching,
    PartialMatch,
    Mismatch
}

public sealed record RouteComparisonResult(
    RouteComparisonStatus Status,
    int PlanFixCount,
    int AircraftFixCount,
    IReadOnlyList<string> MissingFromAircraft,
    IReadOnlyList<string> UnexpectedInAircraft,
    bool OrderDiffers,
    string Summary);

/// <summary>
/// Compares ordered route-fix identifiers from an imported plan and a read-only aircraft/FMS
/// snapshot. This is diagnostic evidence only: it never edits a route or authorizes a procedure.
/// </summary>
public static class RouteCompatibility
{
    public static RouteComparisonResult Compare(
        FlightPlanImportResult? importedPlan,
        IEnumerable<string>? aircraftFixes)
    {
        if (importedPlan is not { IsValid: true, Navigation.MissingFix: false })
            return new(RouteComparisonStatus.Unavailable, 0, 0,
                Array.Empty<string>(), Array.Empty<string>(), false,
                "Imported plan is invalid or has a route discontinuity.");
        return Compare(importedPlan.FixIdents, aircraftFixes);
    }

    public static RouteComparisonResult Compare(
        IEnumerable<string>? planFixes,
        IEnumerable<string>? aircraftFixes)
    {
        var plan = Normalize(planFixes);
        var aircraft = Normalize(aircraftFixes);
        if (plan.Count == 0 || aircraft.Count == 0)
            return new(RouteComparisonStatus.Unavailable, plan.Count, aircraft.Count,
                Array.Empty<string>(), Array.Empty<string>(), false,
                "Route comparison unavailable: one or both fix lists are empty.");

        var aircraftSet = aircraft.ToHashSet(StringComparer.Ordinal);
        var planSet = plan.ToHashSet(StringComparer.Ordinal);
        var missing = plan.Where(x => !aircraftSet.Contains(x)).Distinct(StringComparer.Ordinal).ToArray();
        var unexpected = aircraft.Where(x => !planSet.Contains(x)).Distinct(StringComparer.Ordinal).ToArray();
        var orderDiffers = !plan.SequenceEqual(aircraft, StringComparer.Ordinal);

        var status = missing.Length == 0 && unexpected.Length == 0 && !orderDiffers
            ? RouteComparisonStatus.Matching
            : missing.Length == 0 && unexpected.Length == 0
                ? RouteComparisonStatus.PartialMatch
                : planSet.Overlaps(aircraftSet)
                    ? RouteComparisonStatus.PartialMatch
                    : RouteComparisonStatus.Mismatch;

        var summary = status switch
        {
            RouteComparisonStatus.Matching => "Plan and aircraft fix sequences match.",
            RouteComparisonStatus.PartialMatch => "Route differences detected; verify the route manually.",
            _ => "No reliable route match; do not infer or assign a procedure."
        };
        return new(status, plan.Count, aircraft.Count, missing, unexpected, orderDiffers, summary);
    }

    private static List<string> Normalize(IEnumerable<string>? values)
    {
        if (values is null) return new();
        var result = new List<string>();
        foreach (var value in values)
        {
            // A missing entry invalidates the sequence. Never join two nonadjacent legs.
            if (!ValidIdent(value)) return new();
            result.Add(value.Trim().ToUpperInvariant());
        }
        return result;
    }

    internal static bool ValidIdent(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Any(char.IsAsciiLetterOrDigit)
        && value.Trim().All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}
