using System.Text.Json.Serialization;

namespace ATCX.Core.Continuity;

/// <summary>Ordered, fix-terminated legs only. Restriction strings are opaque to navigation.
/// The vertical module owns parsing and validation (FT and IAS KT).</summary>
public sealed record ProcedureLegEvidence(string Path, RouteFixEvidence Fix,
    string? Altitude = null, string? IndicatedSpeed = null);

public sealed record ProcedureDetail(string Airport, string Transition, [property: JsonRequired] int RouteStart,
    string Source, string Revision, [property: JsonRequired] bool IsSynthetic, DateTimeOffset EffectiveUtc,
    DateTimeOffset ExpiresUtc, ProcedureLegEvidence[] Legs);

/// <summary>Version 1 diagnostic handoff. An imported snapshot cannot establish a licensed
/// source, current crossing, or trusted limits. Never instantiate a clearance from this record.</summary>
public sealed record ProcedureEvidenceV1(FlightIdentity Flight, ProcedureKind Kind, string Ident,
    string Airport, string Runway, string Transition, string Cycle, int RouteStart,
    string PlanSource, string PlanRevision, string AircraftSource, string AircraftRevision,
    bool IsSynthetic, DateTimeOffset EffectiveUtc, DateTimeOffset ExpiresUtc,
    IReadOnlyList<ProcedureLegEvidence> Legs)
{
    public int Schema => 1;
    public string AltitudeUnit => "FT";
    public string IndicatedSpeedUnit => "KT";
    public ProcedureComparisonStatus Match => ProcedureComparisonStatus.MatchingLegEvidence;
    public bool IndependentlyVerified => false;
}

internal static class ProcedureLegReview
{
    private static bool Same(string? a, string? b) => ProcedureCompatibility.Same(a, b);

    internal static ProcedureComparisonResult Check(ProcedureComparisonResult labels, FlightIdentity flight,
        ProcedureEvidence left, ProcedureEvidence right, FlightPlanImportResult? plan,
        IReadOnlyList<RouteFixEvidence>? aircraft, DateTimeOffset? now, DateTimeOffset? captured)
    {
        if (left.Detail is null && right.Detail is null) return labels;
        static ProcedureComparisonResult Fail(string reason) =>
            new(ProcedureComparisonStatus.PartialMatch, reason, [reason]);
        if (left.Detail is not { } a || right.Detail is not { } b || now is null || captured is null ||
            captured > now || now - captured >= TimeSpan.FromMinutes(15))
            return Fail("Both dated leg records are required.");
        var airport = left.Kind == ProcedureKind.Sid ? flight.Origin : flight.Destination;
        if (!Same(a.Airport, airport) || !Same(b.Airport, airport) ||
            !RouteCompatibility.ValidIdent(left.ProcedureIdent) ||
            !RouteCompatibility.ValidIdent(a.Transition) || !Same(a.Transition, b.Transition))
            return Fail("Airport or transition differs.");
        var runway = left.Kind == ProcedureKind.Sid ? plan?.DepartureRunway : plan?.ArrivalRunway;
        if (!string.IsNullOrWhiteSpace(runway) && !ProcedureCompatibility.SameRunway(runway, left.Runway))
            return Fail("Procedure runway conflicts with the parent plan.");
        if (!Valid(a) || !Valid(b) || a.IsSynthetic != b.IsSynthetic ||
            a.EffectiveUtc != b.EffectiveUtc || a.ExpiresUtc != b.ExpiresUtc ||
            a.EffectiveUtc > captured || a.ExpiresUtc <= now)
            return Fail("Missing, mixed or expired data provenance.");
        if (plan?.FixEvidence is not { } route || aircraft is null ||
            a.RouteStart != b.RouteStart || a.RouteStart < 0 ||
            a.Legs.Length != b.Legs.Length || a.Legs.Length != left.TransitionFixes.Count ||
            a.RouteStart > route.Count - a.Legs.Length || b.RouteStart > aircraft.Count - b.Legs.Length)
            return Fail("No continuous route binding.");
        for (var i = 0; i < a.Legs.Length; i++)
        {
            var x = a.Legs[i];
            var y = b.Legs[i];
            var at = a.RouteStart + i;
            if (x?.Fix is null || y?.Fix is null ||
                !(x.Path == "TF" || i == 0 && x.Path == "IF") || x.Path != y.Path ||
                !Same(left.TransitionFixes[i], x.Fix.Ident) || !Same(x.Fix.Region, y.Fix.Region) ||
                !Matches(x.Fix, y.Fix) || !Matches(x.Fix, route[at]) || !Matches(y.Fix, aircraft[at]) ||
                !Matches(x.Fix, aircraft[at]) || !Matches(y.Fix, route[at]) ||
                x.Altitude != y.Altitude || x.IndicatedSpeed != y.IndicatedSpeed)
                return Fail($"Unsupported or inconsistent leg at index {i}.");
        }

        var until = a.ExpiresUtc - captured.Value > TimeSpan.FromMinutes(15)
            ? captured.Value.AddMinutes(15) : a.ExpiresUtc;
        return new(ProcedureComparisonStatus.MatchingLegEvidence,
            "Ordered evidence agrees. Source authorization and restriction semantics remain unverified.", [])
        {
            Handoff = new(flight, left.Kind, left.ProcedureIdent!, airport, left.Runway!, a.Transition,
                left.NavigationCycle!, a.RouteStart, a.Source, a.Revision, b.Source, b.Revision,
                a.IsSynthetic, a.EffectiveUtc, until, Array.AsReadOnly(a.Legs.ToArray()))
        };
    }

    private static bool Matches(RouteFixEvidence a, RouteFixEvidence b) =>
        NavigationFixIdentity.Compare(a, b).Status == FixIdentityStatus.VerifiedSame;

    private static bool Valid(ProcedureDetail value) =>
        value.Legs is { Length: > 0 and <= 256 } && value.EffectiveUtc != default &&
        !string.IsNullOrWhiteSpace(value.Source) && !string.IsNullOrWhiteSpace(value.Revision);
}
