namespace ATCX.Core.Acc;

public enum SectorStatus
{
    NeedsData, Outside, Ambiguous, Confirming, Offered, Accepted, Owned, Blocked, Rejected, Expired
}

/// <summary>
/// Per simulator track, on one event loop. Sector geometry only nominates a
/// candidate. The last confirmed sector retains responsibility until a fresh
/// accepted handoff completes. Owner alone is not evidence of current coverage.
/// </summary>
public sealed class SectorHandoff
{
    private readonly AccSectorDirectory sectors;
    private readonly string trackId;
    private readonly string callsign;
    private AccHandoffCoordinator? workflow;
    private DateTimeOffset lastEvent;
    private AccRadarTrack? latest;

    public SectorHandoff(AccSectorDirectory sectors, string trackId, string callsign)
    {
        ArgumentNullException.ThrowIfNull(sectors);
        ArgumentException.ThrowIfNullOrWhiteSpace(trackId);
        ArgumentException.ThrowIfNullOrWhiteSpace(callsign);
        this.sectors = sectors;
        this.trackId = trackId;
        this.callsign = callsign;
    }

    public string? Owner { get; private set; }
    public string? Candidate { get; private set; }
    public HandoffWorkflow? Pending => workflow?.GetAll().Single();
    public bool IsPending => workflow is not null;
    public long Id { get; private set; }
    public SectorStatus Status { get; private set; } = SectorStatus.NeedsData;
    public string Reason { get; private set; } = "Awaiting fresh sector data.";

    // Two distinct, consecutive observations in the same candidate sector
    // suppress single-frame boundary noise. Never accumulate across outages.
    public SectorStatus Observe(AccRadarTrack? track, DateTimeOffset now, bool clearancePending, bool connected)
    {
        if (!Ready(now, clearancePending, connected)) return Status;
        // A delayed packet from this same aircraft is not a withdrawal. It
        // cannot regress a newer live observation or count as a confirmation.
        if (track is not null && latest is { } live && track.UpdatedAtUtc < live.UpdatedAtUtc &&
            StringComparer.OrdinalIgnoreCase.Equals(track.TrackId, trackId) &&
            StringComparer.OrdinalIgnoreCase.Equals(track.Callsign, callsign) &&
            TrafficAttribution.Fresh(live.UpdatedAtUtc, now)) return Status;
        if (track is null || !StringComparer.OrdinalIgnoreCase.Equals(track.TrackId, trackId) ||
            !StringComparer.OrdinalIgnoreCase.Equals(track.Callsign, callsign) ||
            track.Position is not { Latitude: >= -90 and <= 90, Longitude: >= -180 and <= 180 } ||
            !double.IsFinite(track.AltitudeFeet) || !Enum.IsDefined(track.Source) ||
            !TrafficAttribution.Fresh(track.UpdatedAtUtc, now))
            return Reset(SectorStatus.NeedsData, "Verify track identity, position and timestamp.");

        if (latest is { } prior)
        {
            if (track.UpdatedAtUtc <= prior.UpdatedAtUtc)
            {
                if (track.UpdatedAtUtc == prior.UpdatedAtUtc &&
                    (track.Position != prior.Position || track.AltitudeFeet != prior.AltitudeFeet ||
                     track.Source != prior.Source))
                    return Reset(SectorStatus.NeedsData, "Conflicting observations for the same timestamp.");
                return Status;
            }
            if (prior.Source != track.Source || !TrafficAttribution.Fresh(prior.UpdatedAtUtc, now))
                Reset(SectorStatus.NeedsData, "Track continuity interrupted.");
        }
        latest = track;
        var matches = sectors.FindCovering(track.Position, track.AltitudeFeet).Take(2).ToArray();
        if (matches.Length == 0)
            return Reset(SectorStatus.Outside, "Outside simulated sector coverage; continue contact.");
        var first = matches[0];
        if (matches.Length == 2 && first.CeilingFeet - first.FloorFeet ==
            matches[1].CeilingFeet - matches[1].FloorFeet)
            return Reset(SectorStatus.Ambiguous, "Overlapping simulated sectors require review.");

        if (first.Id == Owner)
        {
            workflow = null;
            Candidate = Owner;
            return Set(SectorStatus.Owned, "Confirmed owner covers this position.");
        }
        if (Candidate != first.Id)
        {
            workflow = null;
            Candidate = first.Id;
            return Set(SectorStatus.Confirming, "Confirm sector crossing with a new observation.");
        }
        if (!IsPending)
        {
            Id++;
            workflow = new AccHandoffCoordinator();
            workflow.UpdateRecommendations([new HandoffRecommendation(callsign, Owner, first.Id,
                first.Frequency, $"Training sector handoff to {first.Id}; review before transfer.")
                { TrackId = trackId }], now);
            return Set(SectorStatus.Offered, "Awaiting receiving sector acceptance.");
        }
        return Status;
    }

    /// <summary>Refresh expiry and blockers. True only for a confirmed, currently covered owner.</summary>
    public bool Check(DateTimeOffset now, bool clearancePending, bool connected)
    {
        if (!Ready(now, clearancePending, connected)) return false;
        if (latest is null || !TrafficAttribution.Fresh(latest.UpdatedAtUtc, now))
            Reset(SectorStatus.NeedsData, "Missing or expired track; continue contact.");
        return Status == SectorStatus.Owned;
    }

    public bool Accept(long id, string by, DateTimeOffset now, bool clearancePending, bool connected) =>
        Change(id, by, AccHandoffStatus.Accepted, now, clearancePending, connected);

    public bool Complete(long id, string by, DateTimeOffset now, bool clearancePending, bool connected) =>
        Change(id, by, AccHandoffStatus.Completed, now, clearancePending, connected);

    public bool Reject(long id, string by, DateTimeOffset now) =>
        Change(id, by, AccHandoffStatus.Rejected, now, false, true);

    private bool Change(long id, string by, AccHandoffStatus next, DateTimeOffset now,
        bool clearancePending, bool connected)
    {
        if (!IsPending || id != Id || !StringComparer.OrdinalIgnoreCase.Equals(by, Candidate) || now < lastEvent)
            return false;
        Check(now, clearancePending, connected);
        if (workflow is null || !workflow.TrySetStatus("#" + trackId, next, now)) return false;
        switch (next)
        {
            case AccHandoffStatus.Accepted:
                Set(SectorStatus.Accepted, "Accepted; original owner retains control until completion.");
                break;
            case AccHandoffStatus.Completed:
                Owner = Candidate;
                workflow = null;
                Set(SectorStatus.Owned, "Sector transfer complete.");
                break;
            case AccHandoffStatus.Rejected:
                Reset(SectorStatus.Rejected, "Sector declined; maintain contact and coordinate again.");
                break;
        }
        return true;
    }

    private bool Ready(DateTimeOffset now, bool clearancePending, bool connected)
    {
        if (now < lastEvent) return false;
        lastEvent = now;
        if (!connected || clearancePending)
        {
            Reset(SectorStatus.Blocked, !connected ? "Restore communication before sector transfer."
                : "Resolve existing clearance or seat transfer before sector transfer.");
            return false;
        }
        if (Pending is { } pending && now - pending.CreatedAtUtc >= TimeSpan.FromMinutes(1))
        {
            Reset(SectorStatus.Expired, "Sector offer expired; verify new evidence.");
            return false;
        }
        return true;
    }

    private SectorStatus Reset(SectorStatus status, string reason)
    {
        workflow = null;
        Candidate = null;
        // Preserve latest as a watermark: no replay after rejection or dropout.
        return Set(status, reason);
    }

    private SectorStatus Set(SectorStatus status, string reason)
    {
        Reason = reason;
        return Status = status;
    }
}
