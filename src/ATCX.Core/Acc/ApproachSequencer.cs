using ATCX.Core.Engine;

namespace ATCX.Core.Acc;

/// <summary>
/// One explicitly assigned arrival from the simulation adapter, not a callsign match or
/// a straight-line ETA inferred from an uncertain route. Stream identifies a shared approach.
/// </summary>
public sealed record ArrivalEstimate(AccRadarTrack Track, string Stream, string Runway,
    DateTimeOffset EstimatedAtUtc, DateTimeOffset ThresholdEtaUtc)
{
    public DateTimeOffset? NotBeforeUtc { get; init; }
    internal DateTimeOffset EarliestUtc => NotBeforeUtc is { } floor && floor > ThresholdEtaUtc
        ? floor : ThresholdEtaUtc;
}

/// <summary>Complete is true only for a verified, airport-scoped set, not a partial radar update.</summary>
public sealed record ArrivalFrame(DateTimeOffset AtUtc, bool Complete,
    IReadOnlyList<ArrivalEstimate> Arrivals, IReadOnlyList<RunwayEvidence> Runways);

public sealed record ArrivalSlot(string TrackId, string Callsign, string Stream, string Runway,
    int ApproachOrder, int RunwayOrder, DateTimeOffset ThresholdEtaUtc, DateTimeOffset ScheduledUtc)
{
    public TimeSpan Delay => ScheduledUtc - ThresholdEtaUtc;
}

public enum ArrivalStatus
{
    Planned, IncompleteTraffic, InvalidEstimate, AmbiguousTrack, RunwayUnavailable, OutOfOrder
}

public sealed record ArrivalSequence(ArrivalStatus Status, IReadOnlyList<ArrivalSlot> Slots)
{
    public bool RequiresControllerApproval => true;
    public bool IsOperationalClearance => false;
    internal static ArrivalSequence Unavailable(ArrivalStatus status) => new(status, Array.Empty<ArrivalSlot>());
}

/// <summary>
/// Deterministic simulation advisories only. Supplied gaps are training parameters, not
/// separation standards. Every evaluation rebuilds from one complete snapshot; never
/// retain or release a previous slot when evidence is missing.
/// </summary>
public sealed class ApproachSequencer
{
    public string Airport { get; }
    private readonly TimeSpan approachSpacing;
    private readonly TimeSpan runwaySpacing;
    private readonly RunwaySafetyGate? reservations;
    private static readonly StringComparer Id = StringComparer.OrdinalIgnoreCase;

    public ApproachSequencer(string airport, TimeSpan approachSpacing, TimeSpan runwaySpacing,
        RunwaySafetyGate? reservations = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(airport);
        Airport = airport.Trim().ToUpperInvariant();
        if (Airport.Length != 4 || !Airport.All(char.IsAsciiLetter))
            throw new ArgumentException("Expected an airport ICAO code.", nameof(airport));
        if (approachSpacing <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(approachSpacing));
        if (runwaySpacing <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(runwaySpacing));
        this.approachSpacing = approachSpacing;
        this.runwaySpacing = runwaySpacing;
        this.reservations = reservations;
    }

    public ArrivalSequence Evaluate(ArrivalFrame? frame, DateTimeOffset now, string? queueLast = null)
    {
        if (frame is not { Complete: true, Arrivals: not null } ||
            !TrafficAttribution.Fresh(frame.AtUtc, now))
            return ArrivalSequence.Unavailable(ArrivalStatus.IncompleteTraffic);

        var traffic = new Dictionary<string, ArrivalEstimate>(Id);
        foreach (var item in frame.Arrivals)
        {
            if (item?.Track is not { } track || string.IsNullOrWhiteSpace(track.TrackId) ||
                string.IsNullOrWhiteSpace(track.Callsign) || !Enum.IsDefined(track.Source) ||
                track.Position is not { Latitude: >= -90 and <= 90, Longitude: >= -180 and <= 180 } ||
                !double.IsFinite(track.AltitudeFeet) ||
                string.IsNullOrWhiteSpace(item.Stream) || string.IsNullOrWhiteSpace(item.Runway) ||
                track.UpdatedAtUtc > frame.AtUtc || item.EstimatedAtUtc > frame.AtUtc ||
                !TrafficAttribution.Fresh(track.UpdatedAtUtc, now) ||
                !TrafficAttribution.Fresh(item.EstimatedAtUtc, now) || item.ThresholdEtaUtc < now)
                return ArrivalSequence.Unavailable(ArrivalStatus.InvalidEstimate);

            var key = track.TrackId.Trim();
            if (!traffic.TryAdd(key, item) && traffic[key] != item)
                return ArrivalSequence.Unavailable(ArrivalStatus.AmbiguousTrack);
        }

        var streams = new Dictionary<string, ArrivalSlot>(Id);
        var runways = new Dictionary<string, ArrivalSlot>(Id);
        var slots = new List<ArrivalSlot>();
        foreach (var (key, item) in traffic.OrderBy(x => Id.Equals(x.Key, queueLast))
            .ThenBy(x => x.Value.EarliestUtc).ThenBy(x => x.Key, Id))
        {
            var stream = item.Stream.Trim().ToUpperInvariant();
            var runway = item.Runway.Trim().ToUpperInvariant();
            streams.TryGetValue(stream, out var approachLead);
            if (!runways.TryGetValue(runway, out var runwayLead) &&
                !Available(frame, runway, now))
                return ArrivalSequence.Unavailable(ArrivalStatus.RunwayUnavailable);

            var at = item.EarliestUtc.ToUniversalTime();
            if (!ApplyGap(ref at, approachLead, approachSpacing) || !ApplyGap(ref at, runwayLead, runwaySpacing))
                return ArrivalSequence.Unavailable(ArrivalStatus.InvalidEstimate);

            var slot = new ArrivalSlot(key, item.Track.Callsign, stream, runway,
                (approachLead?.ApproachOrder ?? 0) + 1, (runwayLead?.RunwayOrder ?? 0) + 1,
                item.ThresholdEtaUtc.ToUniversalTime(), at);
            streams[stream] = runways[runway] = slot;
            slots.Add(slot);
        }

        return new(ArrivalStatus.Planned, Array.AsReadOnly(slots.OrderBy(x => x.ScheduledUtc)
            .ThenBy(x => x.TrackId, Id).ToArray()));
    }

    private bool Available(ArrivalFrame frame, string runway, DateTimeOffset now)
    {
        if (frame.Runways is null) return false;
        // The two ends of one strip cannot be booked as independent active runways.
        var matches = frame.Runways.Where(x => x?.Context is { AirportIcao: { } airport, ActiveRunway: { } active } &&
            RunwaySafetyGate.SameStrip(Airport, runway, airport, active)).Take(2).ToArray();
        return matches.Length == 1 && matches[0].ObservedAt <= frame.AtUtc && matches[0].TrafficAt <= frame.AtUtc &&
            RunwaySafetyGate.IsClear(Airport, runway, matches[0], now) &&
            (reservations is null || reservations.Inspect(Airport, runway, now) == RunwayStatus.Clear);
    }

    private static bool ApplyGap(ref DateTimeOffset at, ArrivalSlot? leader, TimeSpan gap)
    {
        if (leader is null || at - leader.ScheduledUtc >= gap) return true;
        if (DateTimeOffset.MaxValue - leader.ScheduledUtc < gap) return false;
        at = leader.ScheduledUtc + gap;
        return true;
    }
}
