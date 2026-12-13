using System.Text.Json;
using System.Text.RegularExpressions;

namespace ATCX.Core.Continuity;

public sealed record FlightIdentity(string Origin, string Destination, string Callsign, string Aircraft);
public enum NavigationMode { Unavailable, Partial, Mismatch, MatchingLabels }
public sealed record NavigationEvidence(string? Origin = null, string? Destination = null,
    string? PlanCycle = null, string? AircraftCycle = null, bool MissingFix = false)
{
    // Equality is not evidence of currency, procedure equivalence or permission.
    public NavigationMode Compare(FlightIdentity flight)
    {
        if (MissingFix || Different(Origin, flight.Origin) || Different(Destination, flight.Destination))
            return NavigationMode.Mismatch;
        if (string.IsNullOrWhiteSpace(PlanCycle) && string.IsNullOrWhiteSpace(AircraftCycle))
            return NavigationMode.Unavailable;
        if (!Valid(PlanCycle) || !Valid(AircraftCycle)) return NavigationMode.Partial;
        if (PlanCycle != AircraftCycle) return NavigationMode.Mismatch;
        return string.IsNullOrWhiteSpace(Origin) || string.IsNullOrWhiteSpace(Destination)
            ? NavigationMode.Partial : NavigationMode.MatchingLabels;
    }

    private static bool Different(string? a, string b) =>
        !string.IsNullOrWhiteSpace(a) && !string.Equals(a.Trim(), b, StringComparison.OrdinalIgnoreCase);
    private static bool Valid(string? cycle) =>
        cycle is not null && Regex.IsMatch(cycle, @"\A[0-9]{2}(0[1-9]|1[0-4])\z");

    // Optional local OFP JSON subset. No external request, routes or constraints are trusted.
    public static NavigationEvidence FromPlanJson(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            string? Read(string group, string key)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object ||
                    !document.RootElement.TryGetProperty(group, out var section) ||
                    section.ValueKind != JsonValueKind.Object || !section.TryGetProperty(key, out var value))
                    return null;
                return value.ValueKind is JsonValueKind.String or JsonValueKind.Number
                    ? value.ToString().Trim() : null;
            }
            return new(Read("origin", "icao_code"), Read("destination", "icao_code"),
                Read("general", "airac") ?? Read("params", "airac"));
        }
        catch (JsonException) { return new(); }
    }
}

public enum FlightSource { Simulator, AircraftAdapter }
public sealed record FlightSample(DateTimeOffset At, bool OnGround, double AltitudeFeet,
    double VerticalSpeedFpm, double GroundSpeedKnots)
{
    public bool IsUsable(DateTimeOffset now) =>
        At <= now && (now - At).TotalSeconds <= 5 &&
        AltitudeFeet is >= -2000 and <= 100000 && Math.Abs(VerticalSpeedFpm) <= 20000 &&
        GroundSpeedKnots is >= 0 and <= 1500;
}

public enum TrackingMode { Simulator, AircraftAdapter, PilotReports, Conflicting }
public sealed record FlightObservation(TrackingMode Mode, FlightSample? Sample);

/// <summary>Thread-safe latest-sample mailbox. Independent telemetry producers may publish concurrently.</summary>
public sealed class FlightInputs
{
    private readonly object gate = new();
    private readonly Dictionary<FlightSource, FlightSample> recent = new();

    public void Publish(FlightSource source, FlightSample? value, DateTimeOffset now)
    {
        lock (gate)
        {
            if (value is null) { recent.Remove(source); return; }
            if (value.IsUsable(now) && (!recent.TryGetValue(source, out var last) ||
                last.At < value.At || last.At > now)) recent[source] = value;
        }
    }

    public FlightObservation Observe(DateTimeOffset now)
    {
        lock (gate)
        {
            FlightSample? Latest(FlightSource source) =>
                recent.TryGetValue(source, out var sample) && sample.IsUsable(now) ? sample : null;
        var primary = Latest(FlightSource.Simulator);
        var backup = Latest(FlightSource.AircraftAdapter);
        if (primary is not null && backup is not null &&
            (primary.OnGround != backup.OnGround || Math.Abs(primary.AltitudeFeet - backup.AltitudeFeet) > 500 ||
             (Math.Sign(primary.VerticalSpeedFpm) != Math.Sign(backup.VerticalSpeedFpm) &&
              Math.Min(Math.Abs(primary.VerticalSpeedFpm), Math.Abs(backup.VerticalSpeedFpm)) > 300)))
            return new(TrackingMode.Conflicting, null);
            if (primary is not null) return new(TrackingMode.Simulator, primary);
            if (backup is not null) return new(TrackingMode.AircraftAdapter, backup);
            return new(TrackingMode.PilotReports, null);
        }
    }
}
