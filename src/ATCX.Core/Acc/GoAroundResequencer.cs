using ATCX.Core.Continuity;

namespace ATCX.Core.Acc;

/// <summary>
/// One simulation flight, on the flight event loop. A missed approach revokes the old
/// sequence position, not a Tower clearance (the clearance lifecycle owns that).
/// Invoke with a complete, explicit arrival frame on each update; null means feed lost.
/// </summary>
public sealed class GoAroundResequencer
{
    private readonly ApproachSequencer sequencer;
    private readonly FlightContinuityEngine flight;
    private readonly string ownTrackId;
    private static readonly StringComparer Id = StringComparer.OrdinalIgnoreCase;
    private DateTimeOffset? lastRead, lastMissed, withdrawnThrough;
    private ArrivalFrame? lastFrame;
    private ArrivalSlot? admission;
    private ArrivalEstimate? lastOwn;

    public GoAroundResequencer(ApproachSequencer sequencer, FlightContinuityEngine flight, string ownTrackId)
    {
        ArgumentNullException.ThrowIfNull(sequencer);
        ArgumentNullException.ThrowIfNull(flight);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownTrackId);
        if (!Id.Equals(sequencer.Airport, flight.Flight.Destination))
            throw new ArgumentException("Arrival sequence must match the training destination.", nameof(sequencer));
        this.sequencer = sequencer;
        this.flight = flight;
        this.ownTrackId = ownTrackId.Trim();
    }

    public bool AwaitingReentry => flight.LastGoAroundAt is { } missed &&
        flight.Phase is not (FlightPhase.Landing or FlightPhase.TaxiIn or FlightPhase.Parked) &&
        (lastMissed != missed || admission is null || flight.InGoAround);

    private bool Own(ArrivalEstimate item) => Id.Equals(item.Track.TrackId?.Trim(), ownTrackId);

    private void Withdraw(DateTimeOffset at)
    {
        admission = null;
        if (withdrawnThrough is null || at > withdrawnThrough) withdrawnThrough = at;
    }

    public ArrivalSequence Evaluate(ArrivalFrame? frame, DateTimeOffset now)
    {
        // The accepted transition survives a radar outage, even if the next frame
        // arrives after the crew has already reported a second approach.
        if (now < lastRead || flight.IsLate(now) || now < flight.LastGoAroundAt)
            return ArrivalSequence.Unavailable(ArrivalStatus.OutOfOrder);
        lastRead = now;
        if (flight.LastGoAroundAt is { } missed && missed != lastMissed)
        {
            lastMissed = missed;
            Withdraw(missed);
        }

        if (frame is not null && (frame.AtUtc > now || frame.AtUtc < lastFrame?.AtUtc))
            return ArrivalSequence.Unavailable(ArrivalStatus.OutOfOrder);
        if (frame is not { Complete: true, Arrivals: not null, Runways: not null } ||
            !TrafficAttribution.Fresh(frame.AtUtc, now))
        {
            Withdraw(now);
            return ArrivalSequence.Unavailable(ArrivalStatus.IncompleteTraffic);
        }
        if (lastFrame is { } prior && frame.AtUtc == prior.AtUtc &&
            (!frame.Arrivals.SequenceEqual(prior.Arrivals) || !frame.Runways.SequenceEqual(prior.Runways)))
            return ArrivalSequence.Unavailable(ArrivalStatus.OutOfOrder);

        // Never select the aircraft by callsign or accept a newly reused track ID.
        if (frame.Arrivals.Any(x => x?.Track is null || Own(x) != (x.Track.Source == AccTrafficSource.OwnAircraft) ||
            (Own(x) && !Id.Equals(x.Track.Callsign, flight.Flight.Callsign))))
        {
            Withdraw(frame.AtUtc);
            return ArrivalSequence.Unavailable(ArrivalStatus.AmbiguousTrack);
        }
        var matching = frame.Arrivals.Where(Own).Distinct().Take(2).ToArray();
        if (matching.Length > 1)
        {
            Withdraw(frame.AtUtc);
            return ArrivalSequence.Unavailable(ArrivalStatus.AmbiguousTrack);
        }
        var own = matching.SingleOrDefault();
        if (own is not null && lastOwn is not null &&
            (own.EstimatedAtUtc < lastOwn.EstimatedAtUtc || own.Track.UpdatedAtUtc < lastOwn.Track.UpdatedAtUtc))
            return ArrivalSequence.Unavailable(ArrivalStatus.OutOfOrder);
        lastFrame = frame with { Arrivals = frame.Arrivals.ToArray(), Runways = frame.Runways.ToArray() };
        var eligiblePhase = flight.Phase is FlightPhase.Approach or FlightPhase.Final ||
            (lastMissed is null && flight.Phase == FlightPhase.Descent);
        if (own is null || !eligiblePhase || flight.InGoAround || flight.IsHolding || flight.Unable ||
            flight.Inputs.Observe(now).Mode == TrackingMode.Conflicting)
        {
            Withdraw(frame.AtUtc);
            return sequencer.Evaluate(frame with { Arrivals = frame.Arrivals.Where(x => !Own(x)).ToArray() }, now);
        }

        if (own.EstimatedAtUtc <= withdrawnThrough || own.Track.UpdatedAtUtc <= withdrawnThrough)
            return ArrivalSequence.Unavailable(ArrivalStatus.OutOfOrder);

        var sameQueue = admission is not null && Id.Equals(admission.Runway, own.Runway?.Trim()) &&
            Id.Equals(admission.Stream, own.Stream?.Trim());
        // Append behind traffic already committed to this stream or runway once.
        // Preserve that time floor on subsequent updates; later arrivals cannot
        // keep pushing the same flight to the tail.
        if (sameQueue && own.EarliestUtc < admission!.ScheduledUtc)
        {
            var delayed = own with { NotBeforeUtc = admission.ScheduledUtc };
            frame = frame with { Arrivals = frame.Arrivals.Select(x => Own(x) ? delayed : x).ToArray() };
        }

        var rejoin = lastMissed is not null && !sameQueue;
        var plan = sequencer.Evaluate(frame, now, rejoin ? ownTrackId : null);
        if (plan.Status != ArrivalStatus.Planned) Withdraw(frame.AtUtc);
        else
        {
            lastOwn = own;
            if (rejoin) admission = plan.Slots.Single(x => Id.Equals(x.TrackId, ownTrackId));
        }
        return plan;
    }
}
