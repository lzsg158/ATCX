using ATCX.Core.Control;
using ATCX.Core.Domain;

namespace ATCX.Core.Continuity;

public sealed partial class FlightAutomation
{
    // Session-local review, not an instruction. Never persist or recover approval.
    private sealed record VerticalReview(DateTimeOffset At, long Handoff, TrackingMode Mode,
        long Revision, object Binding, NavigationEvidence Navigation);
    private VerticalReview? reentry;

    // This flag gates return to the approach profile, not independently issued
    // Departure restrictions during the missed approach.
    public bool AwaitingVerticalReentry => Session.Phase < FlightPhase.Final &&
        Session.LastGoAroundAt is { } missed &&
        (reentry is null || !CurrentCycle(reentry.At, missed) || !ReentryConditions);

    internal bool AwaitingVerticalReentryAt(DateTimeOffset now) =>
        Session.LastGoAroundAt.HasValue && !VerticalReentryValid(ClearanceKind.Descend, now);

    private bool ReentryConditions => Session.Phase == FlightPhase.Approach && !Session.InGoAround &&
        ReadyForVertical(ControllerPosition.Approach);

    private bool ReadyForVertical(ControllerPosition seat) =>
        !Session.Unable && !Session.IsHolding && Handoffs.Owner == seat &&
        !Handoffs.IsPending && !SectorTransferPending && Clearances.Connected;

    private bool CurrentCycle(DateTimeOffset at, DateTimeOffset missed) =>
        at > missed && (Clearances.VerticalReconnectedAt is not { } restored || at > restored);

    private bool PostMissedSample(FlightSample sample, DateTimeOffset missed) =>
        CurrentCycle(sample.At, missed) && !Session.PredatesPhase(sample);

    /// <summary>
    /// Trusted simulation Approach review only. Reporting a new phase, receiving
    /// telemetry or completing a handoff alone cannot restore a vertical profile.
    /// A new issue and readback are still required after this review.
    /// </summary>
    public bool TryReenterVertical(ControllerPosition by, long handoff, FlightObservation observation,
        DateTimeOffset now)
    {
        if (by != ControllerPosition.Approach || handoff != Handoffs.Id ||
            Session.LastGoAroundAt is not { } missed || !ReentryConditions || Clearances.BlocksHandoff ||
            observation is not { Sample: { OnGround: false } sample, Binding: not null } ||
            !PostMissedSample(sample, missed) || !InOrder(now)) return false;

        var live = Session.Inputs.Observe(now);
        if (!ReferenceEquals(live.Sample, sample) || !ReferenceEquals(live.Binding, observation.Binding) ||
            live.Mode != observation.Mode || live.SourceRevision != observation.SourceRevision ||
            VerticalReentryValid(ClearanceKind.Descend, now)) return false;
        reentry = new(now, handoff, live.Mode, live.SourceRevision, observation.Binding, Session.Navigation);
        return true;
    }

    private bool VerticalReentryValid(ClearanceKind kind, DateTimeOffset now)
    {
        if (Session.LastGoAroundAt is not { } missed || Session.Phase >= FlightPhase.Final) return true;
        if (now < lastEvent || Session.IsLate(now)) return false;

        // Do not set reentry here. This path can only authorize a new, explicitly
        // issued restriction in the current missed-approach cycle. ClearanceSession
        // also pins the cycle, issuer, source and requires a matching readback.
        if (Session.Phase == FlightPhase.Climb && Session.InGoAround)
            return kind is ClearanceKind.Climb or ClearanceKind.Maintain &&
                ReadyForVertical(ControllerPosition.Departure) &&
                Session.Inputs.Observe(now) is { Sample: { OnGround: false } sample, Binding: not null } &&
                PostMissedSample(sample, missed);

        if (reentry is not { } review || now < review.At) return false;
        var live = Session.Inputs.Observe(now);
        if (ReentryConditions && CurrentCycle(review.At, missed) && review.Handoff == Handoffs.Id &&
            review.Navigation == Session.Navigation && live.Sample is { OnGround: false } &&
            live.Mode == review.Mode && live.SourceRevision == review.Revision &&
            ReferenceEquals(live.Binding, review.Binding)) return true;
        reentry = null;
        return false;
    }
}
