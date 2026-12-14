using ATCX.Core.Continuity;
using ATCX.Core.Vertical;

namespace ATCX.Core.Tests;

// Entirely fictional crossing: coordinates, runway, cycle currency and bounds are test inputs.
// No production trust provider or published airport procedures are implied by these fixtures.
internal sealed class SyntheticProcedureConstraints(VerifiedProcedureCrossing? crossing)
    : IProcedureConstraintSource
{
    public VerifiedProcedureCrossing? Resolve(FlightIdentity flight, DateTimeOffset now) => crossing;

    public static ProcedureConstraintResult Evaluate(FlightIdentity flight, DateTimeOffset now,
        string? planCycle, string? aircraftCycle, ProcedureKind kind, string? altitude, string? speed)
    {
        var fix = new RouteFixEvidence("SYN1", 0, 0);
        var planned = new ProcedureEvidence(kind, "SYN-" + kind, "09", planCycle, [fix.Ident]);
        var onboard = planned with { NavigationCycle = aircraftCycle };
        var nav = new NavigationEvidence(flight.Origin, flight.Destination, planCycle, aircraftCycle);
        var source = new SyntheticProcedureConstraints(new(flight, "synthetic", "fixture-1", now,
            now.AddMinutes(1), true, [new(planned, 0, fix, altitude, speed)]));
        return ProcedureConstraints.Evaluate(flight, nav, fix, [new(planned, onboard, 0)], source, now);
    }
}
