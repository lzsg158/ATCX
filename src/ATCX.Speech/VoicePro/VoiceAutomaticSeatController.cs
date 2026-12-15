using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;

namespace ATCX.Speech.VoicePro;

/// <summary>Preserve the same trusted voice reviewer when enabling automatic
/// seat coordination. VoiceReadbackBridge still checks the ticket, final,
/// confidence, parameters and live Core session before any acceptance.</summary>
public sealed class VoiceAutomaticSeatController : IVoiceReadbackController
{
    private readonly AutomaticSeatController seats;
    private readonly IVoiceReadbackController source;

    public VoiceAutomaticSeatController(IVoiceReadbackController source, IEnumerable<ISimulationSeatReceiver> receivers)
    {
        seats = new(source, receivers);
        this.source = source;
    }

    public bool RouteReviewPending => seats.RouteReviewPending;

    public SimulationInput? Poll(SimulationFrame frame) => seats.Poll(frame);

    public bool VerifyReference(FlightIdentity flight, NavigationEvidence navigation,
        ClearanceInstruction instruction) => seats.VerifyReference(flight, navigation, instruction);

    public OperationalContext? ReviewReadback(FlightIdentity flight, ClearanceRecord issued, DateTimeOffset now) =>
        source.ReviewReadback(flight, issued, now);
}
