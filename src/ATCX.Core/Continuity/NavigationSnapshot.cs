using System.Text.Json;
using System.Text.Json.Serialization;

namespace ATCX.Core.Continuity;

/// <summary>ATCX interchange only. An operator-provided snapshot is never a live vendor connection.</summary>
public sealed record NavigationSnapshot(
    FlightIdentity Flight, DateTimeOffset CapturedUtc, string? Cycle,
    RouteFixEvidence[]? AircraftFixes, ProcedureEvidence[]? PlannedProcedures,
    ProcedureEvidence[]? AircraftProcedures)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        MaxDepth = 12,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<ProcedureKind>(allowIntegerValues: false) }
    };

    public static NavigationSnapshot Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 1048576)
            throw new InvalidDataException("Missing or oversized navigation snapshot.");
        var item = JsonSerializer.Deserialize<NavigationSnapshot>(json, Options);
        if (item?.Flight is null || item.CapturedUtc == default || item.AircraftFixes?.Length > 2048 ||
            item.AircraftFixes?.Any(f => f is null || string.IsNullOrWhiteSpace(f.Ident)) == true ||
            !Valid(item.PlannedProcedures) || !Valid(item.AircraftProcedures))
            throw new InvalidDataException("Incomplete navigation snapshot.");
        return item;
    }

    private static bool Valid(ProcedureEvidence[]? items) =>
        items is null || (items.Length <= 3 && items.All(p => p is not null &&
            Enum.IsDefined(p.Kind) && (p.Detail is null || p.Detail.Legs is { Length: > 0 and <= 256 }) &&
            p.TransitionFixes is { Count: <= 256 } && !p.TransitionFixes.Any(string.IsNullOrWhiteSpace)));

    public bool Applies(FlightIdentity flight, DateTimeOffset now) =>
        Flight == flight && CapturedUtc <= now && now - CapturedUtc <= TimeSpan.FromMinutes(15);

    public static NavigationReview Review(FlightIdentity flight, FlightPlanImportResult? plan,
        NavigationSnapshot? snapshot, string? enteredCycle, bool missingFix, DateTimeOffset now)
    {
        var active = snapshot?.Applies(flight, now) == true ? snapshot : null;
        var typed = enteredCycle?.Trim();
        var cycleConflict = !string.IsNullOrEmpty(typed) && !string.IsNullOrWhiteSpace(active?.Cycle)
            && active.Cycle.Trim() != typed;
        var evidence = NavigationReview.Compare(flight, plan,
            string.IsNullOrEmpty(typed) ? active?.Cycle : typed, active?.AircraftFixes,
            active?.PlannedProcedures, active?.AircraftProcedures, now, active?.CapturedUtc);
        var typedOnly = string.IsNullOrWhiteSpace(active?.Cycle) &&
            evidence.Procedures.Values.Any(x => x.Handoff is not null);
        if (!missingFix && !cycleConflict && !typedOnly) return evidence;
        var procedures = evidence.Procedures.ToDictionary();
        NavigationReview.WithdrawHandoffs(procedures);
        return evidence with { Procedures = procedures, HasConflict = true, Evidence = evidence.Evidence with { MissingFix = true } };
    }
}
