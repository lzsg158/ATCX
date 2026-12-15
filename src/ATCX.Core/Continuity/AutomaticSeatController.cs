using ATCX.Core.Acc;
using ATCX.Core.Control;
using ATCX.Core.Domain;

namespace ATCX.Core.Continuity;

/// <summary>Explicitly registered receiving station for simulation only. Decide
/// non-blockingly from independent station evidence, not the pilot, an LLM, the
/// passage of time or a change of phase. Return null if the station is uncertain.
/// Acceptance and completion are separate decisions on separate live frames.</summary>
public interface ISimulationSeatReceiver
{
    ControllerPosition Seat { get; }
    SimulationInput.Respond? Review(SimulationFrame frame);
}

/// <summary>One instance per simulation driver. The trusted source still supplies
/// all commands, physical observations and readbacks, but never receiver replies.
/// Core still owns permission checks, sector gates, phase proposals and retries.
/// This adapter only adds post-completion proposals and dispatches receiver
/// reviews to the target station. No default receiver or auto-acknowledgement.
/// The host must allow idle polls between source events for seat decisions.</summary>
public sealed class AutomaticSeatController : ISimulationController
{
    private readonly ISimulationController source;
    private readonly Dictionary<ControllerPosition, ISimulationSeatReceiver> stations = new();
    private SimulationFrame? previous, accepted, deferred;
    private long? invalidOffer;

    public AutomaticSeatController(ISimulationController source, IEnumerable<ISimulationSeatReceiver> receivers)
    {
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        ArgumentNullException.ThrowIfNull(receivers);
        foreach (var station in receivers)
        {
            ArgumentNullException.ThrowIfNull(station);
            var seat = station.Seat;
            if (ReferenceEquals(station, source) || !Enum.IsDefined(seat) ||
                stations.Values.Any(other => ReferenceEquals(other, station)) ||
                !stations.TryAdd(seat, station))
                throw new ArgumentException("Register independent, unique receiving stations.", nameof(receivers));
        }
    }

    public bool RouteReviewPending => source.RouteReviewPending;

    public bool VerifyReference(FlightIdentity flight, NavigationEvidence navigation,
        ClearanceInstruction instruction) => source.VerifyReference(flight, navigation, instruction);

    public SimulationInput? Poll(SimulationFrame frame)
    {
        var prior = previous;
        previous = frame;
        if (frame.Target is null) invalidOffer = null;
        else if (!Live(frame) || prior is not null &&
            (!SameSource(prior, frame) || (prior.HandoffId == frame.HandoffId && !SameStream(prior, frame))))
            invalidOffer = frame.HandoffId;
        if (accepted is { } review && (frame.HandoffStatus != AccHandoffStatus.Accepted ||
            review.Target != frame.Target || !ReferenceEquals(review.Current, frame.Current) ||
            !SameStream(review, frame)))
            accepted = null;

        // Never starve a link loss, withdrawal, sensor frame, or pilot input.
        // Only a registered target may supply Respond, never the proposing side.
        var transition = deferred ?? prior;
        deferred = null;
        var input = source.Poll(frame);
        if (input is not null)
        {
            // Only a same-frame runway publication may defer an otherwise
            // eligible transition. Recheck everything against the original
            // completion time on the next poll; never cache a command.
            if (input is SimulationInput.Publish && ReferenceEquals(input.Frame, frame) &&
                NextSeat(transition, frame) is not null) deferred = transition;
            return input is SimulationInput.Respond ? null : input;
        }
        if (!Live(frame) || frame.Current?.Status is ClearanceStatus.AwaitingReadback
            or ClearanceStatus.Active or ClearanceStatus.Executing) return null;

        if (frame.Target is not { } target)
            return NextSeat(transition, frame) is { } to ? new SimulationInput.Offer(frame, to) : null;

        if (!stations.TryGetValue(target, out var receiver) || receiver.Seat != target ||
            !SeatHandoff.Permitted(frame.Owner, target, frame.State.Phase) ||
            frame.HandoffStatus is not (AccHandoffStatus.Pending or AccHandoffStatus.Accepted)) return null;
        var reply = receiver.Review(frame);
        if (reply is null || !ReferenceEquals(reply.Frame, frame) ||
            reply.By != target || reply.Id != frame.HandoffId) return null;

        if (reply.Response == AccHandoffStatus.Rejected) return reply;
        if (invalidOffer == frame.HandoffId) return null;
        if (frame.HandoffStatus == AccHandoffStatus.Pending && reply.Response == AccHandoffStatus.Accepted)
        {
            accepted = frame;
            return reply;
        }
        // Do not complete an acceptance carried across a source rebind, hold,
        // ownership change or navigation replacement. Core expires old offers.
        return frame.HandoffStatus == AccHandoffStatus.Accepted && accepted is not null &&
            reply.Response == AccHandoffStatus.Completed ? reply : null;
    }

    private ControllerPosition? NextSeat(SimulationFrame? prior, SimulationFrame frame)
    {
        if (frame.Target is not null || prior is null || !SameStream(prior, frame) || prior.Target is not null ||
            prior.Current is not { Status: ClearanceStatus.Active } active ||
            frame.Current is not { Status: ClearanceStatus.Completed } done ||
            done.Id != active.Id || done.Instruction != active.Instruction ||
            done.Owner != active.Owner || done.OwnerRevision != active.OwnerRevision ||
            done.Owner != frame.Owner || done.OwnerRevision != frame.HandoffId ||
            done.UpdatedAt < prior.State.CapturedAt || done.UpdatedAt > frame.State.CapturedAt ||
            frame.State.CapturedAt - done.UpdatedAt > TimeSpan.FromSeconds(5)) return null;

        // Only the transition, never a stored completed record. Other legs
        // already have phase proposals from FlightAutomation.Coordinate.
        var next = (frame.Owner, frame.State.Phase, done.Instruction.Kind) switch
        {
            (ControllerPosition.Clearance, FlightPhase.AtStand, ClearanceKind.Route)
                when frame.Observation.Sample!.GroundSpeedKnots <= 1 => ControllerPosition.Ground,
            (ControllerPosition.Ground, FlightPhase.TaxiOut, ClearanceKind.Taxi)
                when frame.State.AtHoldingPoint && frame.Observation.Sample!.GroundSpeedKnots <= 1
                    => ControllerPosition.Tower,
            (ControllerPosition.Center, FlightPhase.Descent, ClearanceKind.Descend) => ControllerPosition.Approach,
            _ => (ControllerPosition?)null
        };
        return next is { } to && stations.ContainsKey(to) && SeatHandoff.Permitted(frame.Owner, to, frame.State.Phase)
            ? to : null;
    }

    private static bool Live(SimulationFrame frame) =>
        frame.Connected && !frame.State.IsHolding && !frame.State.Unable && frame.AwaitingReview is null &&
        frame.Observation is { Mode: TrackingMode.Simulator, Binding: not null,
            Sample: { Simulator.CanCorrelate: true } sample } && sample.IsUsable(frame.State.CapturedAt) &&
        sample.OnGround == (frame.State.Phase is FlightPhase.AtStand or FlightPhase.Pushback
            or FlightPhase.TaxiOut or FlightPhase.Takeoff or FlightPhase.Landing or FlightPhase.TaxiIn);

    // Desktop recomputes equivalent evidence each tick. Compare the full
    // revision (not just AIRAC labels), as ClearanceSession does across ticks.
    private static bool SameSource(SimulationFrame a, SimulationFrame b) =>
        ReferenceEquals(a.State.Flight, b.State.Flight) &&
        ReferenceEquals(a.Observation.Binding, b.Observation.Binding) &&
        a.Observation.SourceRevision == b.Observation.SourceRevision &&
        a.State.CapturedAt <= b.State.CapturedAt && a.Navigation == b.Navigation;

    private static bool SameStream(SimulationFrame a, SimulationFrame b) =>
        Live(a) && Live(b) && SameSource(a, b) && a.State.Phase == b.State.Phase &&
        a.State.LastGoAroundAt == b.State.LastGoAroundAt && a.Owner == b.Owner &&
        a.HandoffId == b.HandoffId;
}
