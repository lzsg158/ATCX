using ATCX.Core.Acc;
using ATCX.Core.Domain;

namespace ATCX.Core.Continuity;

public sealed partial class FlightAutomation
{
    private SectorHandoff? sectors;
    private FlightSample? sectorFrame;
    private long sourceRevision;
    private DateTimeOffset? seatProposalAt;
    private (SectorStatus Status, string? Name, long Id, Language Language)? announced;

    public SectorStatus? AirspaceStatus => sectors?.Status;
    public HandoffWorkflow? SectorOffer => sectors?.Pending;
    public long SectorOfferId => sectors?.Id ?? 0;

    // A sector may be prepared before Departure releases the aircraft. It is
    // NOT the active ACC owner until both distinct handshakes have completed.
    public string? ActiveSector => Handoffs.Owner == ControllerPosition.Center &&
        sectors?.Status == SectorStatus.Owned ? sectors.Owner : null;

    /// <summary>
    /// Optional host opt-in, once per flight. No directory means no sector claim;
    /// normal six-seat communications continue. Supply synthetic MSFS sectors,
    /// never a guessed FIR/frequency from a plan or speech result.
    /// </summary>
    public void ConfigureAirspace(AccSectorDirectory directory, string ownshipTrackId)
    {
        if (sectors is not null || Handoffs.IsPending || Clearances.BlocksHandoff)
            throw new InvalidOperationException("Configure once outside a pending transfer or clearance.");
        sectors = new(directory, ownshipTrackId, Session.Flight.Callsign);
        SectorTransferPending = Handoffs.Owner == ControllerPosition.Center;
    }

    private bool InAirspace => Handoffs.Owner is ControllerPosition.Departure or ControllerPosition.Center &&
        Session.Phase is FlightPhase.Climb or FlightPhase.Cruise or FlightPhase.Descent or FlightPhase.Approach &&
        !Session.InGoAround &&
        !(Handoffs.Owner == ControllerPosition.Departure && Session.Phase == FlightPhase.Approach &&
          Session.LastGoAroundAt.HasValue);

    /// <summary>
    /// After publishing a simulator sample, submit its paired ownship fix before
    /// Tick. Pass null on withdrawal. A report or unrelated radar return is not
    /// a substitute for this frame. No phase or seat is advanced by this method.
    /// </summary>
    public SectorStatus? ObserveAirspace(AccRadarTrack? track, DateTimeOffset now)
    {
        if (sectors is null || !InOrder(now)) return AirspaceStatus;
        // Pair the new fix before refreshing an existing ACC vertical authority.
        // Refreshing against the previous sample would interrupt every healthy frame.
        var tracking = TrackingAccAltitude;
        if (!tracking) Clearances.Refresh(now);
        var observation = Session.Inputs.Observe(now);
        if (sectorFrame is not null && observation.SourceRevision != sourceRevision)
            InterruptAirspace(now);
        if (track is not null && sectorFrame is not null && ReferenceEquals(observation.Sample, sectorFrame) &&
            track.UpdatedAtUtc < sectorFrame.At) return AirspaceStatus;
        if (InAirspace && observation.Mode == TrackingMode.Simulator &&
            observation.Sample is { OnGround: false } sample &&
            track is { Source: AccTrafficSource.OwnAircraft } &&
            sample.At == track.UpdatedAtUtc && sample.AltitudeFeet == track.AltitudeFeet)
        {
            sectorFrame = sample;
            sourceRevision = observation.SourceRevision;
            sectors.Observe(track, now, Clearances.BlocksHandoff && !tracking, Clearances.Connected);
        }
        else
            InterruptAirspace(now);
        SyncTransfers(now);
        if (tracking)
        {
            Clearances.Refresh(now);
            SyncTransfers(now);
        }
        return AirspaceStatus;
    }

    public bool ReviewSector(long id, string receivingSector, AccHandoffStatus action, DateTimeOffset now)
    {
        if (sectors is null || id != sectors.Id || !sectors.IsPending || Handoffs.IsPending ||
            !StringComparer.OrdinalIgnoreCase.Equals(receivingSector, sectors.Candidate) ||
            action is not (AccHandoffStatus.Accepted or AccHandoffStatus.Completed or AccHandoffStatus.Rejected) ||
            !InOrder(now)) return false;
        Clearances.Refresh(now);
        RefreshSector(now);
        var changed = action switch
        {
            AccHandoffStatus.Accepted => sectors.Accept(id, receivingSector, now,
                Clearances.BlocksHandoff, Clearances.Connected),
            AccHandoffStatus.Completed => sectors.Complete(id, receivingSector, now,
                Clearances.BlocksHandoff, Clearances.Connected),
            AccHandoffStatus.Rejected => sectors.Reject(id, receivingSector, now),
            _ => false
        };
        SyncTransfers(now);
        return changed;
    }

    partial void InterruptAirspace(DateTimeOffset now)
    {
        if (sectors is null) return;
        sectorFrame = null;
        sectors.Observe(null, now, Clearances.BlocksHandoff, Clearances.Connected);
        SyncTransfers(now);
    }

    private void SyncTransfers(DateTimeOffset now)
    {
        // No new Center clearance on an unverified or disputed sector. An
        // existing active clearance already blocks sector changes independently.
        SectorTransferPending = sectors!.IsPending ||
            (Handoffs.Owner == ControllerPosition.Center && InAirspace &&
                sectors.Status != SectorStatus.Owned && !Clearances.BlocksHandoff);
        if (InAirspace && Handoffs.IsPending && sectors.Status != SectorStatus.Owned)
            Handoffs.Cancel(now);
    }

    private bool RefreshSector(DateTimeOffset now)
    {
        var observation = Session.Inputs.Observe(now);
        if (!InAirspace || observation.Mode != TrackingMode.Simulator ||
            sectorFrame is null || !ReferenceEquals(observation.Sample, sectorFrame) ||
            sourceRevision != observation.SourceRevision)
        {
            InterruptAirspace(now);
            return false;
        }
        var owned = sectors!.Check(now, Clearances.BlocksHandoff && !TrackingAccAltitude, Clearances.Connected);
        SyncTransfers(now);
        return owned;
    }

    partial void CheckSectorGate(DateTimeOffset now, ref bool blocked)
    {
        if (sectors is null) return;
        if (Session.InGoAround && Handoffs.Owner == ControllerPosition.Departure)
        {
            blocked = true;
            return;
        }
        if (!InAirspace) return;
        blocked = !RefreshSector(now) || Session.IsHolding || Session.Unable;
    }

    partial void CoordinateAirspace(DateTimeOffset now, ref bool managed)
    {
        if (sectors is null) return;
        if (!InAirspace)
        {
            if (sectorFrame is not null) InterruptAirspace(now);
            return;
        }
        // The normal flight dialogue stays active even when coverage drops.
        // Unchecked phase changes cannot bypass a configured sector workflow.
        managed = true;
        if (!RefreshSector(now) || Handoffs.IsPending || Session.IsHolding || Session.Unable ||
            sectorFrame!.At == seatProposalAt) return;
        var next = (Handoffs.Owner, Session.Phase) switch
        {
            (ControllerPosition.Departure, FlightPhase.Cruise or FlightPhase.Descent) =>
                ControllerPosition.Center,
            (ControllerPosition.Center, FlightPhase.Approach) => ControllerPosition.Approach,
            _ => (ControllerPosition?)null
        };
        if (next.HasValue && Offer(next.Value, now)) seatProposalAt = sectorFrame.At;
    }

    partial void AnnounceAirspace(Language language, ref string message)
    {
        if (sectors is null || !InAirspace) return;
        var state = (sectors.Status, sectors.Candidate, sectors.Id, language);
        if (announced == state) return;
        announced = state;
        var (zh, en) = sectors.Status switch
        {
            SectorStatus.Owned => ($"已核实模拟扇区 {sectors.Owner}，以当前席位为准。",
                $"Training sector {sectors.Owner} verified. Current seat retains control."),
            SectorStatus.Offered or SectorStatus.Accepted => ($"模拟扇区 {sectors.Candidate} 移交尚未完成，保持联系。",
                $"Training sector {sectors.Candidate} transfer pending. Maintain contact."),
            SectorStatus.Outside or SectorStatus.Ambiguous => ("模拟扇区覆盖不明确，保持联系，核对位置。",
                "Sector coverage unclear. Maintain contact and verify position."),
            SectorStatus.Expired or SectorStatus.Rejected => ("扇区移交未完成，保持联系，重新协调。",
                "Sector transfer incomplete. Maintain contact and coordinate again."),
            SectorStatus.Blocked => ("扇区移交暂停，核对指令及通信状态。",
                "Sector transfer paused. Verify outstanding instructions and link."),
            _ => ("等待核实扇区位置，保持联系。", "Awaiting verified sector position. Maintain contact.")
        };
        message += " " + (language == Language.ChineseMandarin ? zh : en);
    }
}
