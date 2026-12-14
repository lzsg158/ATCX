using System.Text.Json;
using System.Text.Json.Serialization;

namespace ATCX.Core.Continuity;

/// <summary>Explicit local export. Whitelist measurements and enums only, never input text,
/// accounts, URLs, operator metadata, routes, raw titles or transcripts.</summary>
public static class NavigationDiagnostic
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter() }
    };

    public static string Export(DateTimeOffset now, FlightPhase phase, FlightObservation observation,
        NavigationCompatibility decision, FlightPlanFormat format, bool manual, SimulatorNavigation? gps,
        bool phaseHint, bool familySelected)
    {
        var sample = observation.Sample?.IsUsable(now) == true ? observation.Sample : null;
        var live = observation.Mode == TrackingMode.Simulator && sample != null;
        var review = decision.Review;
        var evidence = review.Evidence;
        return JsonSerializer.Serialize(new
        {
            Schema = 1, CapturedUtc = now.ToUniversalTime(), Phase = phase,
            Tracking = observation.Mode, observation.SourceRevision,
            SampleUtc = sample?.At.ToUniversalTime(), sample?.OnGround, sample?.AltitudeFeet,
            sample?.VerticalSpeedFpm, sample?.GroundSpeedKnots,
            GpsPointCount = live && gps?.Fresh(now) == true ? gps.WaypointCount : (int?)null,
            PhaseHintPresent = live && phaseHint, FamilySelected = live && familySelected,
            PlanFormat = format, Manual = manual, evidence.Revision,
            PlanCycle = NavigationEvidence.Valid(evidence.PlanCycle) ? evidence.PlanCycle : null,
            AircraftCycle = NavigationEvidence.Valid(evidence.AircraftCycle) ? evidence.AircraftCycle : null,
            decision.PlanCycleSource, decision.AircraftCycleSource, decision.Capabilities, decision.Status, decision.Cycles,
            review.HasConflict, Sequence = review.Sequence.Status, Identity = review.Identity.Status,
            Procedures = review.Procedures.ToDictionary(pair => pair.Key, pair => pair.Value.Status)
        }, Options);
    }
}
