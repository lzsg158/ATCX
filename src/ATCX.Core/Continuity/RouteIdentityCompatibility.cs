namespace ATCX.Core.Continuity;

public sealed record RouteIdentityComparisonResult(
    RouteComparisonStatus Status,
    int ComparedFixCount,
    IReadOnlyList<FixIdentityResult> Fixes,
    string Summary);

/// <summary>
/// Compares ordered navlog fix snapshots using identifier, coordinates and optional
/// region/facility discriminators. This is diagnostic only, never a route mutation.
/// </summary>
public static class RouteIdentityCompatibility
{
    public static RouteIdentityComparisonResult Compare(
        FlightPlanImportResult? importedPlan,
        IReadOnlyList<RouteFixEvidence>? aircraftFixes)
    {
        if (importedPlan is not { IsValid: true, Navigation.MissingFix: false } ||
            importedPlan.FixEvidence is not { Count: > 0 } planFixes ||
            aircraftFixes is not { Count: > 0 } ||
            RouteCompatibility.Compare(importedPlan.FixIdents, planFixes.Select(f => f?.Ident ?? ""))
                .Status != RouteComparisonStatus.Matching)
            return new(RouteComparisonStatus.Unavailable, 0, Array.Empty<FixIdentityResult>(),
                "Coordinate route comparison unavailable: one or both structured fix snapshots are missing.");

        var count = Math.Min(planFixes.Count, aircraftFixes.Count);
        var results = new List<FixIdentityResult>(count);
        for (var i = 0; i < count; i++)
            results.Add(NavigationFixIdentity.Compare(planFixes[i], aircraftFixes[i]));

        var sameLength = planFixes.Count == aircraftFixes.Count;
        var allSame = sameLength && results.All(x => x.Status == FixIdentityStatus.VerifiedSame);
        var anyDifferent = results.Any(x => x.Status == FixIdentityStatus.Different);
        var status = allSame ? RouteComparisonStatus.Matching
            : !sameLength || anyDifferent ? RouteComparisonStatus.PartialMatch
            : RouteComparisonStatus.Unavailable;
        var summary = status switch
        {
            RouteComparisonStatus.Matching => "All ordered fixes match by identifier and coordinate evidence.",
            RouteComparisonStatus.PartialMatch => "Structured route differences detected; manual navigation verification required.",
            _ => "Insufficient coordinate identity evidence; route identity is unverified."
        };
        return new(status, count, results, summary);
    }
}
