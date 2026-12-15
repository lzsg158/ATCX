using ATCX.Core.Acc;
using ATCX.Core.Domain;

namespace ATCX.Core.Continuity;

/// <summary>
/// Separate receiving console for a single supervised simulation flight. Core
/// routes each proposal to its registered station. No instructor, radio, timer
/// or aircraft event can produce an acceptance; only a single explicit response
/// from the receiving console during its synchronous event-loop pulse can do so.
/// </summary>
public sealed class SupervisedSeatDesk
{
    private sealed class Receiver(SupervisedSeatDesk desk, ControllerPosition seat) : ISimulationSeatReceiver
    {
        public ControllerPosition Seat => seat;
        public SimulationInput.Respond? Review(SimulationFrame frame) => desk.Review(Seat, frame);
    }

    private sealed record Decision(SimulationFrame Shown, ControllerPosition By, AccHandoffStatus Response);
    private Decision? pending;
    private bool closed, dispatching;

    public IReadOnlyList<ISimulationSeatReceiver> Receivers { get; }
    public SimulationFrame? Displayed { get; private set; }

    public SupervisedSeatDesk() => Receivers = Array.AsReadOnly(Enum.GetValues<ControllerPosition>()
        .Select(seat => (ISimulationSeatReceiver)new Receiver(this, seat)).ToArray());

    public void Close()
    {
        closed = true;
        Displayed = null;
        pending = null;
    }

    public void Dispatch(SimulationFrame displayed, ControllerPosition by, AccHandoffStatus response, Action pulse)
    {
        ArgumentNullException.ThrowIfNull(displayed);
        ArgumentNullException.ThrowIfNull(pulse);
        if (closed || dispatching || !ReferenceEquals(Displayed, displayed) || displayed.Target != by ||
            (displayed.HandoffStatus, response) is not
                ((AccHandoffStatus.Pending, AccHandoffStatus.Accepted or AccHandoffStatus.Rejected) or
                 (AccHandoffStatus.Accepted, AccHandoffStatus.Completed or AccHandoffStatus.Rejected))) return;

        Displayed = null;
        pending = new(displayed, by, response);
        dispatching = true;
        try { pulse(); }
        finally { pending = null; dispatching = false; }
    }

    private SimulationInput.Respond? Review(ControllerPosition seat, SimulationFrame live)
    {
        var decision = pending;
        pending = null;
        if (closed || seat != live.Target || live.HandoffStatus is not
            (AccHandoffStatus.Pending or AccHandoffStatus.Accepted) || !Ready(live, live.State.CapturedAt))
            return null;
        if (decision is null)
        {
            Displayed = live;
            return null;
        }

        var shown = decision.Shown;
        if (seat != decision.By || !Ready(shown, live.State.CapturedAt) ||
            !ReferenceEquals(shown.State.Flight, live.State.Flight) ||
            !ReferenceEquals(shown.Observation.Binding, live.Observation.Binding) ||
            shown.Observation.SourceRevision != live.Observation.SourceRevision ||
            shown.Navigation != live.Navigation || !ReferenceEquals(shown.Current, live.Current) ||
            shown.State.Phase != live.State.Phase || shown.State.LastGoAroundAt != live.State.LastGoAroundAt ||
            shown.State.AtHoldingPoint != live.State.AtHoldingPoint || shown.State.PushbackComplete != live.State.PushbackComplete ||
            shown.HandoffId != live.HandoffId || shown.Owner != live.Owner || shown.Target != live.Target ||
            shown.HandoffStatus != live.HandoffStatus || shown.VerticalOwner != live.VerticalOwner) return null;
        return new(live, shown.HandoffId, decision.By, decision.Response);
    }

    private static bool Ready(SimulationFrame frame, DateTimeOffset now) =>
        frame.Connected && !frame.State.IsHolding && !frame.State.Unable && frame.AwaitingReview is null &&
        frame.State.CapturedAt <= now && now - frame.State.CapturedAt <= TimeSpan.FromSeconds(5) &&
        frame.Observation is { Mode: TrackingMode.Simulator, Binding: not null,
            Sample: { Simulator.CanCorrelate: true } sample } && sample.IsUsable(now);
}
