namespace ATCX.Core.Continuity;

public enum NavigationSource { Unknown, PlanDeclaration, PilotReport, ImportedSnapshot, SimulatorGps, InferredTitle }

/// <summary>A single active simulator GPS waypoint. It cannot supply an FMC cycle or full route.</summary>
public sealed record SimulatorNavigation(DateTimeOffset ReceivedUtc, RouteFixEvidence Next, int WaypointCount)
{
    public NavigationSource Source => NavigationSource.SimulatorGps;
    public bool Fresh(DateTimeOffset now) => (now - ReceivedUtc).TotalSeconds is >= 0 and <= 5;

    public static SimulatorNavigation? Decode(DateTimeOffset now, double active, double count,
        double latitude, double longitude, string? ident) =>
        active is 1 or -1 && count is >= 1 and <= 2048 && count == Math.Truncate(count) &&
        latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180 &&
        RouteCompatibility.ValidIdent(ident)
            ? new(now, new(ident!.Trim(), latitude, longitude), (int)count) : null;
}
