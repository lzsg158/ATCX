namespace ATCX.Core.Continuity;

public enum CompatibilityStatus { Missing, Partial, MixedCycles, Conflict, LabelsOnly, MatchingRoute, MatchingLegs }
public enum CycleRelation { Unknown, SameAsReference, Older, PlanOlder, AircraftOlder, Other }

[Flags]
public enum NavigationCapabilities
{
    PilotReports = 1, Telemetry = 2, CompareLabels = 4, CompareRoute = 8, InspectLegs = 16,
    GpsObservation = 32, PhaseHint = 64
}

public sealed record NavigationCompatibility(CompatibilityStatus Status, CycleRelation Cycles,
    NavigationSource AircraftCycleSource, NavigationCapabilities Capabilities,
    string Reason, string NextAction, NavigationReview Review)
{
    public NavigationSource PlanCycleSource => string.IsNullOrWhiteSpace(Review.Evidence.PlanCycle)
        ? NavigationSource.Unknown : NavigationSource.PlanDeclaration;

    // Reference is optional and supplied by the host. No calendar, currency or clearance is inferred.
    public static NavigationCompatibility Assess(FlightIdentity flight, FlightPlanImportResult? plan,
        NavigationSnapshot? snapshot, string? enteredCycle, bool missingFix, DateTimeOffset now,
        TrackingMode tracking, string? referenceCycle = null, long planRevision = 0, long snapshotRevision = 0,
        long simulatorRevision = 0)
    {
        var active = snapshot?.Applies(flight, now) == true ? snapshot : null;
        var review = NavigationSnapshot.Review(flight, plan, active, enteredCycle, missingFix, now);
        var origin = !string.IsNullOrWhiteSpace(enteredCycle) ? NavigationSource.PilotReport :
            !string.IsNullOrWhiteSpace(active?.Cycle) ? NavigationSource.ImportedSnapshot : NavigationSource.Unknown;
        var nav = review.Evidence with
        {
            Revision = new(planRevision, active is null ? 0 : snapshotRevision, active?.CapturedUtc, origin, simulatorRevision)
        };
        review = review with { Evidence = nav };
        var caps = NavigationCapabilities.PilotReports;
        if (tracking is TrackingMode.Simulator or TrackingMode.AircraftAdapter)
            caps |= NavigationCapabilities.Telemetry;
        var valid = NavigationEvidence.Valid(nav.PlanCycle) && NavigationEvidence.Valid(nav.AircraftCycle);
        var relation = CycleRelation.Unknown;
        if (valid)
        {
            caps |= NavigationCapabilities.CompareLabels;
            var order = string.CompareOrdinal(nav.PlanCycle, nav.AircraftCycle);
            relation = order < 0 ? CycleRelation.PlanOlder : order > 0 ? CycleRelation.AircraftOlder :
                !NavigationEvidence.Valid(referenceCycle) ? CycleRelation.Unknown :
                nav.PlanCycle == referenceCycle ? CycleRelation.SameAsReference :
                string.CompareOrdinal(nav.PlanCycle, referenceCycle) < 0 ? CycleRelation.Older : CycleRelation.Other;
        }
        if (review.Identity.ComparedFixCount > 0) caps |= NavigationCapabilities.CompareRoute;
        NavigationCompatibility Result(CompatibilityStatus status, string reason, string action) =>
            new(status, relation, origin, caps, reason,
                (caps.HasFlag(NavigationCapabilities.Telemetry) ? "" : "请人工报告位置和意向。") + action, review);

        if (nav.MissingFix || review.HasConflict && (!valid || nav.PlanCycle == nav.AircraftCycle ||
            !ProcedureCompatibility.Same(nav.Origin, flight.Origin) ||
            !ProcedureCompatibility.Same(nav.Destination, flight.Destination)))
            return Result(CompatibilityStatus.Conflict, "航班、航段或程序证据冲突", "核对航班与航段，重新协调。");
        if (valid && nav.PlanCycle != nav.AircraftCycle)
            return Result(CompatibilityStatus.MixedCycles, "计划和机载周期不同", "核对两侧版本并重新申请审核。");
        if (plan is not { IsValid: true } || review.Labels == NavigationMode.Unavailable)
            return Result(CompatibilityStatus.Missing, "计划或周期缺失", "重读计划、打开历史或手输航路。");
        if (review.Labels != NavigationMode.MatchingLabels)
            return Result(CompatibilityStatus.Partial, "周期或机场资料不全", "报告机载周期并核对起讫机场。");
        if (review.Identity.Status != RouteComparisonStatus.Matching)
            return Result(CompatibilityStatus.LabelsOnly, "仅周期标签一致", "补充带坐标的航段快照。");
        if (!review.Procedures.Values.Any(x => x.Handoff is not null))
            return Result(CompatibilityStatus.MatchingRoute, "航路点一致，程序未经核验", "核对程序来源及有效期。");
        caps |= NavigationCapabilities.InspectLegs;
        return Result(CompatibilityStatus.MatchingLegs, "所列程序航段证据一致", "请管制员独立核验资料和许可。");
    }
}

// Session-local generations. Replacing either input invalidates a reviewed reference even at the same AIRAC.
public sealed record NavigationRevision(long Plan, long Snapshot, DateTimeOffset? Captured, NavigationSource CycleSource,
    long Simulator = 0);
