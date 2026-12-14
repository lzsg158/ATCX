using ATCX.Core.Control;
using ATCX.Core.Domain;

namespace ATCX.Core.Continuity;

public sealed partial class FlightAutomation
{
    // Session-local review, not an instruction. Never persist or recover approval.
    private sealed record VerticalReview(DateTimeOffset At, long Handoff, TrackingMode Mode,
        long Revision, object Binding, NavigationEvidence Navigation);
    private VerticalReview? reentry;

    public bool AwaitingVerticalReentry => Session.Phase < FlightPhase.Final &&
        Session.LastGoAroundAt is { } missed &&
        (reentry is null || reentry.At <= missed || !ReentryConditions);

    internal bool AwaitingVerticalReentryAt(DateTimeOffset now) =>
        Session.LastGoAroundAt.HasValue && !VerticalReentryValid(ClearanceKind.Descend, now);

    private bool ReentryConditions => Session.Phase == FlightPhase.Approach && !Session.InGoAround &&
        !Session.Unable && !Session.IsHolding && Handoffs.Owner == ControllerPosition.Approach &&
        !Handoffs.IsPending && !SectorTransferPending && Clearances.Connected;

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
            sample.At <= missed || Session.PredatesPhase(sample) || !InOrder(now)) return false;

        var live = Session.Inputs.Observe(now);
        if (!ReferenceEquals(live.Sample, sample) || !ReferenceEquals(live.Binding, observation.Binding) ||
            live.Mode != observation.Mode || live.SourceRevision != observation.SourceRevision ||
            VerticalReentryValid(ClearanceKind.Descend, now)) return false;
        reentry = new(now, handoff, live.Mode, live.SourceRevision, observation.Binding, Session.Navigation);
        return true;
    }

    private bool VerticalReentryValid(ClearanceKind _, DateTimeOffset now)
    {
        if (Session.LastGoAroundAt is not { } missed || Session.Phase >= FlightPhase.Final) return true;
        if (reentry is not { } review || now < review.At || now < lastEvent || Session.IsLate(now)) return false;
        var live = Session.Inputs.Observe(now);
        if (ReentryConditions && missed < review.At && review.Handoff == Handoffs.Id &&
            review.Navigation == Session.Navigation && live.Sample is { OnGround: false } &&
            live.Mode == review.Mode && live.SourceRevision == review.Revision &&
            ReferenceEquals(live.Binding, review.Binding)) return true;
        reentry = null;
        return false;
    }
}
