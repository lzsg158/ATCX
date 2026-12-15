using ATCX.Core.Control;
using ATCX.Core.Domain;

namespace ATCX.Core.Continuity;

public enum RouteStage { Issue, Monitor, Readback }
public sealed record RouteCheck(FlightIdentity Flight, NavigationEvidence Navigation, FlightObservation Observation,
    long OwnerRevision, DateTimeOffset At, ClearanceRecord? Current, RouteStage Stage);
public sealed record RouteOrder(RouteCheck Check, long Id, string Reference, DateTimeOffset ObservedAt,
    OperationalContext Context, IReadOnlyList<RouteFixEvidence> ApprovedFixes, bool Finish = false);
public sealed record RouteProof(RouteCheck Check, string Reference, FlightPlanImportResult Plan,
    NavigationSnapshot Snapshot, long PlanRevision, long SnapshotRevision);

/// <summary>Trusted host registration only. A positive issue is an explicit,
/// one-use local simulation authorization with a monotonically increasing ID.
/// Rediscover the approved path and operational context independently on every
/// call, including readback. Never derive them from the pilot or a language model.</summary>
public interface ISimulationRouteAuthority
{
    RouteOrder? Authorize(RouteCheck check);
}

/// <summary>Independent nonblocking source of the reviewed plan and onboard
/// observations, keyed by its own reference. Not the issuing authority.</summary>
public interface ISimulationRouteReviewer
{
    RouteProof? Review(RouteCheck check);
}

/// <summary>Single-flight route-only adapter. It never creates runway, taxi,
/// altitude or procedure clearances. No timers or automatic readbacks. The
/// driver and ClearanceSession remain the only dispatch and acceptance gates.</summary>
public sealed class ReviewedRouteController : ISimulationController
{
    private sealed record BoundRoute(RouteCheck Check, long Id, string Reference, RouteFixEvidence[] Path);
    private readonly FlightContinuityEngine session;
    private readonly ISimulationRouteAuthority authority;
    private readonly ISimulationRouteReviewer reviewer;
    private long consumed;
    private BoundRoute? bound;

    public ReviewedRouteController(FlightContinuityEngine session, ISimulationRouteAuthority authority,
        ISimulationRouteReviewer reviewer)
    {
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        this.authority = authority ?? throw new ArgumentNullException(nameof(authority));
        this.reviewer = reviewer ?? throw new ArgumentNullException(nameof(reviewer));
        if (ReferenceEquals(authority, reviewer))
            throw new ArgumentException("Route authority and reviewer must be independent.", nameof(reviewer));
    }

    public bool RouteReviewPending { get; private set; }

    public SimulationInput? Poll(SimulationFrame frame)
    {
        RouteReviewPending = false;
        if (!frame.Connected || frame.Owner != ControllerPosition.Clearance || frame.Target is not null ||
            frame.State.Phase != FlightPhase.AtStand || frame.State.Unable || frame.State.IsHolding ||
            frame.Current?.Status is ClearanceStatus.Completed or ClearanceStatus.Executing)
        {
            bound = null;
            return null;
        }

        var monitoring = frame.Current?.Status is ClearanceStatus.Active or ClearanceStatus.AwaitingReadback;
        var check = new RouteCheck(frame.State.Flight, frame.Navigation, frame.Observation, frame.HandoffId,
            frame.State.CapturedAt, frame.Current, monitoring ? RouteStage.Monitor : RouteStage.Issue);
        var order = Evaluate(check);
        if (order is null)
        {
            RouteReviewPending = true;
            return null;
        }
        if (!monitoring)
            return new SimulationInput.Issue(frame, order.Id, new(ClearanceKind.Route, order.Reference), order.Context);
        return order.Finish ? new SimulationInput.Finish(frame, order.Id, order.Context) : null;
    }

    public OperationalContext? ReviewReadback(FlightIdentity flight, ClearanceRecord issued, DateTimeOffset now)
    {
        if (issued.Status != ClearanceStatus.AwaitingReadback || issued.IssuedAt > now || issued.ExpiresAt <= now ||
            !ReferenceEquals(session.Flight, flight)) return null;
        return Evaluate(new(flight, session.Navigation, session.Inputs.Observe(now), issued.OwnerRevision,
            now, issued, RouteStage.Readback))?.Context;
    }

    public bool VerifyReference(FlightIdentity flight, NavigationEvidence navigation, ClearanceInstruction instruction) =>
        bound is { } valid && ReferenceEquals(valid.Check.Flight, flight) && navigation == valid.Check.Navigation &&
        instruction == new ClearanceInstruction(ClearanceKind.Route, valid.Reference) && Current(valid.Check, betweenPolls: true);

    private RouteOrder? Evaluate(RouteCheck check)
    {
        var prior = bound;
        bound = null; // No old proof survives an exception, withdrawal or failed review.
        if (!Current(check)) return null;
        try
        {
            var order = authority.Authorize(check);
            if (order is null || !ReferenceEquals(order.Check, check) || order.Id <= 0 || order.Id == long.MaxValue)
                return null;
            if (check.Stage == RouteStage.Issue)
            {
                if (order.Id <= Math.Max(consumed, check.Current?.Id ?? 0)) return null;
                consumed = order.Id; // A denied order requires a fresh independent decision.
            }
            else if (prior is null || order.Id != prior.Id || order.Reference != prior.Reference ||
                check.Current is not { Owner: ControllerPosition.Clearance, Phase: FlightPhase.AtStand } item ||
                item.Id != prior.Id || item.OwnerRevision != check.OwnerRevision ||
                item.Instruction != new ClearanceInstruction(ClearanceKind.Route, prior.Reference) ||
                check.OwnerRevision != prior.Check.OwnerRevision || check.Navigation != prior.Check.Navigation ||
                check.At < prior.Check.At || !ReferenceEquals(check.Observation.Binding, prior.Check.Observation.Binding) ||
                check.Observation.LastGroundMotion != prior.Check.Observation.LastGroundMotion)
                return null;

            if (order.Finish && (check.Stage != RouteStage.Monitor || check.Current?.Status != ClearanceStatus.Active) ||
                order.ObservedAt < check.Observation.Sample!.At || order.ObservedAt > check.At ||
                order.Context is not { Authority: AuthorityMode.AuthorizedSimulation, TrafficPictureFresh: true,
                    WeatherCurrent: true, RunwayStatusVerified: true } || order.Context.AirportIcao != check.Flight.Origin ||
                order.Reference is not { Length: > 0 and <= 64 } key || !char.IsAsciiLetterOrDigit(key[0]) ||
                !key.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '-' or '/') ||
                order.ApprovedFixes is not { Count: >= 2 and <= 2048 }) return null;
            var approved = order.ApprovedFixes.ToArray();
            if (check.Stage != RouteStage.Issue && !approved.SequenceEqual(prior!.Path)) return null;

            var proof = reviewer.Review(check);
            if (proof is null || !ReferenceEquals(proof.Check, check) || proof.Reference != key ||
                !Matches(check, proof, approved) || !Current(check)) return null;
            bound = new(check, order.Id, key, approved);
            return order;
        }
        catch (Exception) { return null; } // Driver heartbeat and pilot reports continue.
    }

    private bool Current(RouteCheck check, bool betweenPolls = false)
    {
        if (!ReferenceEquals(session.Flight, check.Flight) || session.Phase != FlightPhase.AtStand ||
            session.Unable || session.IsHolding || session.Navigation != check.Navigation ||
            !betweenPolls && !ReferenceEquals(session.Navigation, check.Navigation) ||
            check.Observation is not { Mode: TrackingMode.Simulator, Binding: not null,
                Sample: { OnGround: true, GroundSpeedKnots: <= 1, Simulator.CanCorrelate: true } sample } ||
            !sample.IsUsable(check.At) || check.At - sample.At > TimeSpan.FromSeconds(3) ||
            check.Navigation.Compare(check.Flight) != NavigationMode.MatchingLabels ||
            check.Navigation.Revision is not { Plan: > 0, Snapshot: > 0, Captured: { } at,
                CycleSource: NavigationSource.ImportedSnapshot } revision ||
            revision.Simulator != check.Observation.SourceRevision || at > check.At ||
            check.At - at > TimeSpan.FromMinutes(15)) return false;
        var live = session.Inputs.Observe(check.At);
        return live.Mode == TrackingMode.Simulator && ReferenceEquals(live.Binding, check.Observation.Binding) &&
            ReferenceEquals(live.Sample, sample) && live.SourceRevision == revision.Simulator;
    }

    private static bool Matches(RouteCheck check, RouteProof proof, RouteFixEvidence[] approved)
    {
        var plan = proof.Plan;
        var snapshot = proof.Snapshot;
        if (plan is not { IsValid: true, HasNavlog: true, Error: null,
                FixEvidence.Count: >= 2 and <= 2048, FixIdents.Count: >= 2 and <= 2048 } ||
            plan.Callsign != check.Flight.Callsign || plan.Aircraft != check.Flight.Aircraft ||
            !plan.FixEvidence.SequenceEqual(approved) ||
            snapshot is not { AircraftFixes.Length: >= 2 and <= 2048 } ||
            snapshot.PlannedProcedures is { Length: > 0 } || snapshot.AircraftProcedures is { Length: > 0 } ||
            !string.IsNullOrWhiteSpace(plan.DepartureRunway) || !string.IsNullOrWhiteSpace(plan.ArrivalRunway) ||
            !snapshot.Applies(check.Flight, check.At)) return false;
        var comparison = NavigationCompatibility.Assess(check.Flight, plan, snapshot, null, false, check.At,
            TrackingMode.Simulator, planRevision: proof.PlanRevision, snapshotRevision: proof.SnapshotRevision,
            simulatorRevision: check.Observation.SourceRevision);
        return comparison.Status == CompatibilityStatus.MatchingRoute && !comparison.Review.HasConflict &&
            comparison.Review.Identity.ComparedFixCount == approved.Length &&
            comparison.Review.Sequence.Status == RouteComparisonStatus.Matching &&
            comparison.Review.Evidence == check.Navigation;
    }
}
