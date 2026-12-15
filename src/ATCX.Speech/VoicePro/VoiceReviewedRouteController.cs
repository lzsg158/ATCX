using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;

namespace ATCX.Speech.VoicePro;

/// <summary>
/// Opt-in, single-flight route source. The optional supervised station retains
/// link loss, cancellation and later seats; it cannot substitute for a route
/// review. VoiceReadbackBridge still requires a bound, correct pilot echo.
/// </summary>
public sealed class VoiceReviewedRouteController : IVoiceReadbackController
{
    private readonly ReviewedRouteController route;
    private readonly InstructorSimulationController? instructor;

    public VoiceReviewedRouteController(FlightContinuityEngine session, ISimulationRouteAuthority authority,
        ISimulationRouteReviewer reviewer, InstructorSimulationController? instructor = null)
    {
        route = new(session, authority, reviewer);
        this.instructor = instructor;
    }

    public bool RouteReviewPending { get; private set; }

    public SimulationInput? Poll(SimulationFrame frame)
    {
        RouteReviewPending = false;
        // Keep the receiving console and instructor's live view on the same
        // driver frame even while the automatic route source owns dispatch.
        var manual = instructor?.Poll(frame);
        if (manual is SimulationInput.Link or SimulationInput.Cancel ||
            frame.Owner != ControllerPosition.Clearance || frame.State.Phase != FlightPhase.AtStand)
            return manual;
        var proposed = route.Poll(frame);
        RouteReviewPending = route.RouteReviewPending;
        return proposed;
    }

    public bool VerifyReference(FlightIdentity flight, NavigationEvidence navigation, ClearanceInstruction instruction) =>
        instruction.Kind == ClearanceKind.Route
            ? route.VerifyReference(flight, navigation, instruction)
            : instructor?.VerifyReference(flight, navigation, instruction) == true;

    public OperationalContext? ReviewReadback(FlightIdentity flight, ClearanceRecord issued, DateTimeOffset now) =>
        issued.Instruction.Kind == ClearanceKind.Route
            ? route.ReviewReadback(flight, issued, now)
            : instructor?.ReviewReadback(flight, issued, now);
}
