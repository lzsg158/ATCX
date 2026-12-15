using ATCX.Core.Acc;
using ATCX.Core.Continuity;

namespace ATCX.Core.Vertical;

public sealed record RouteProvenance(string Destination, string Cycle, double ElevationFeet,
    string Source, string Revision, DateTimeOffset EffectiveUtc, DateTimeOffset ExpiresUtc);

public sealed record NativeRoutePosition(FlightSample Sample, SimulatorNavigation Gps, GeoPoint Position);

public sealed record RouteDistanceAdvisory(string NextFix, double RemainingNm, RouteProvenance Reference,
    DateTimeOffset SampleUtc, DateTimeOffset GpsUtc)
{
    public bool IsClearance => false;
}

/// <summary>
/// Session-local, explicitly reviewed, straight-leg simulation estimate. The native
/// GPS identifies only the next fix. This is NOT a complete active-FMS readout,
/// a verified procedure, a forecast or an IVerticalSimulationSource.
/// </summary>
public sealed class ReviewedRouteDistance
{
    private readonly FlightContinuityEngine session;
    private readonly NavigationEvidence navigation;
    private readonly FlightObservation anchor;
    private readonly RouteFixEvidence[] fixes;
    private readonly double[] remaining;
    private readonly RouteProvenance reference;
    private readonly DateTimeOffset confirmedAt;
    private int lastNext;
    private SimulatorNavigation? lastGps;
    private readonly FlightPhase reviewedPhase;

    private ReviewedRouteDistance(FlightContinuityEngine session, NavigationEvidence navigation,
        FlightObservation anchor, RouteFixEvidence[] fixes, double[] remaining, RouteProvenance reference,
        DateTimeOffset now)
    {
        this.session = session;
        reviewedPhase = session.Phase;
        this.navigation = navigation;
        this.anchor = anchor;
        this.fixes = fixes;
        this.remaining = remaining;
        this.reference = reference;
        confirmedAt = now;
    }

    public static ReviewedRouteDistance? Confirm(FlightContinuityEngine session, FlightPlanImportResult plan,
        NavigationSnapshot snapshot, RouteProvenance data, DateTimeOffset now, bool confirmed)
    {
        var nav = session.Navigation;
        var flight = session.Flight;
        var observed = session.Inputs.Observe(now);
        if (!confirmed || observed is not { Binding: not null, Mode: TrackingMode.Simulator,
                Sample: { Simulator.CanCorrelate: true } } ||
            nav.Revision is not { Plan: > 0, Snapshot: > 0, CycleSource: NavigationSource.ImportedSnapshot } revision ||
            revision.Simulator != observed.SourceRevision || revision.Captured != snapshot.CapturedUtc ||
            !snapshot.Applies(flight, now) || plan is not { IsValid: true, HasNavlog: true } ||
            !Same(plan.Callsign, flight.Callsign) || !Same(plan.Aircraft, flight.Aircraft) ||
            !Same(data.Destination, flight.Destination) || data.Cycle != nav.PlanCycle ||
            data.ElevationFeet is not (>= -2000 and <= 20000) || string.IsNullOrWhiteSpace(data.Source) ||
            string.IsNullOrWhiteSpace(data.Revision) || data.Source.Length > 140 || data.Revision.Length > 64 ||
            data.Source.Any(char.IsControl) || data.Revision.Any(char.IsControl) || data.EffectiveUtc == default ||
            data.EffectiveUtc > snapshot.CapturedUtc || data.ExpiresUtc <= now ||
            snapshot.AircraftFixes is not { Length: >= 2 and <= 2048 } onboard ||
            plan.FixEvidence is not { } planned || planned.Count != onboard.Length ||
            plan.FixIdents.Count != onboard.Length) return null;

        var review = NavigationCompatibility.Assess(flight, plan, snapshot, null, false, now, observed.Mode,
            planRevision: revision.Plan, snapshotRevision: revision.Snapshot, simulatorRevision: revision.Simulator);
        if (review.Status is not (CompatibilityStatus.MatchingRoute or CompatibilityStatus.MatchingLegs) ||
            review.Review.HasConflict || review.Review.Evidence != nav ||
            review.Review.Procedures.Values.Any(p => p.Handoff?.IsSynthetic == true)) return null;

        var chain = planned.ToArray(); // Freeze the reviewed chain; never reread mutable input lists.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remaining = new double[chain.Length];
        for (int i = chain.Length - 1; i >= 0; i--)
        {
            if (NavigationFixIdentity.Compare(chain[i], onboard[i], 0.05).Status != FixIdentityStatus.VerifiedSame ||
                !Same(chain[i].Ident, plan.FixIdents[i]) || !seen.Add(chain[i].Ident.Trim())) return null;
            if (i == chain.Length - 1) continue;
            var leg = AccConflictDetector.DistanceNm(Point(chain[i]), Point(chain[i + 1]));
            if (leg is not (>= 0.1 and <= 5000)) return null;
            remaining[i] = remaining[i + 1] + leg;
        }
        if (!Same(chain[0].Ident, flight.Origin) || !Same(chain[^1].Ident, flight.Destination) ||
            remaining[0] > 10000) return null;
        return new(session, nav, observed, chain, remaining, data, now);
    }

    public RouteDistanceAdvisory? Measure(NativeRoutePosition? input, DateTimeOffset now,
        Func<long, bool> isCurrentGeneration)
    {
        if (input is not { Sample: { OnGround: false, Simulator: { CanCorrelate: true } source } sample,
                Gps: { } gps, Position: { Latitude: > -90 and < 90, Longitude: >= -180 and <= 180 } position } ||
            now < confirmedAt || now >= reference.ExpiresUtc || now - navigation.Revision!.Captured > TimeSpan.FromMinutes(15) ||
            session.IsLate(now) || session.IsHolding || session.InGoAround || session.LastGoAroundAt >= confirmedAt ||
            session.Phase is not (FlightPhase.Climb or FlightPhase.Cruise or FlightPhase.Descent or FlightPhase.Approach or FlightPhase.Final) ||
            session.Phase != reviewedPhase || !ReferenceEquals(session.Navigation, navigation) || !sample.IsUsable(now) ||
            !gps.Fresh(now) || gps.WaypointCount != fixes.Length || gps.ReceivedUtc < lastGps?.ReceivedUtc ||
            gps.ReceivedUtc == lastGps?.ReceivedUtc && gps != lastGps ||
            gps.ReceivedUtc < navigation.Revision.Captured || (sample.At - gps.ReceivedUtc).TotalSeconds is < 0 or > 2 ||
            !Bound(sample, now)) return null;
        int next = Array.FindIndex(fixes, f =>
            NavigationFixIdentity.Compare(f, gps.Next, 0.05).Status == FixIdentityStatus.VerifiedSame);
        if (next < 1 || lastNext > 0 && (next < lastNext || next > lastNext + 1) ||
            !OnLeg(position, Point(fixes[next - 1]), Point(fixes[next]))) return null;
        var nm = AccConflictDetector.DistanceNm(position, Point(fixes[next])) + remaining[next];
        var before = session.Navigation;
        var phase = session.Phase;
        if (nm is not (>= 0 and <= 10000) || !isCurrentGeneration(source.Generation) ||
            !ReferenceEquals(before, session.Navigation) || session.Phase != phase ||
            session.IsHolding || session.InGoAround || !Bound(sample, now)) return null;
        lastNext = next;
        lastGps = gps;
        return new(fixes[next].Ident, nm, reference, sample.At, gps.ReceivedUtc);
    }

    private bool Bound(FlightSample sample, DateTimeOffset now)
    {
        var observed = session.Inputs.Observe(now);
        return observed.Mode == TrackingMode.Simulator && ReferenceEquals(observed.Sample, sample) &&
            ReferenceEquals(anchor.Binding, observed.Binding) && observed.SourceRevision == anchor.SourceRevision &&
            anchor.Sample!.Simulator == sample.Simulator;
    }

    private static bool Same(string? a, string b) => !string.IsNullOrWhiteSpace(a) &&
        string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static GeoPoint Point(RouteFixEvidence fix) => new(fix.Latitude!.Value, fix.Longitude!.Value);

    // Great-circle projection onto the finite active leg, never onto a nearby
    // parallel leg. Conservative simulation display limits; not navigation minima.
    private static bool OnLeg(GeoPoint position, GeoPoint start, GeoPoint end)
    {
        const double radius = 3440.065;
        static double Bearing(GeoPoint from, GeoPoint to)
        {
            const double rad = Math.PI / 180;
            double a = from.Latitude * rad, b = to.Latitude * rad, d = (to.Longitude - from.Longitude) * rad;
            return Math.Atan2(Math.Sin(d) * Math.Cos(b),
                Math.Cos(a) * Math.Sin(b) - Math.Sin(a) * Math.Cos(b) * Math.Cos(d));
        }
        double arc = AccConflictDetector.DistanceNm(start, position) / radius;
        double angle = Bearing(start, position) - Bearing(start, end);
        double cross = Math.Asin(Math.Clamp(Math.Sin(arc) * Math.Sin(angle), -1, 1)) * radius;
        double along = Math.Atan2(Math.Sin(arc) * Math.Cos(angle), Math.Cos(arc)) * radius;
        return Math.Abs(cross) <= 2 && along >= -0.05 &&
            along <= AccConflictDetector.DistanceNm(start, end) + 0.05;
    }
}
