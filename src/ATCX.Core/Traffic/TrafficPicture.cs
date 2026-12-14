using ATCX.Core.Acc;

namespace ATCX.Core.Traffic;

/// <summary>Link only when a trusted adapter has an explicit object association for this session.</summary>
public sealed record TrafficSample(AccRadarTrack Track, string? AircraftModel = null, uint? LinkedSimObjectId = null)
{
    public static bool KnownAiState(string? state) => state?.Trim().ToLowerInvariant() is
        "init" or "sleep" or "flt plan" or "startup" or "preflight support" or "clearance" or
        "push back 1" or "push back 2" or "pre taxi out" or "taxi out" or "takeoff 1" or "takeoff 2" or
        "t&g depart" or "enroute" or "pattern" or "landing" or "rollout" or "go around" or "taxi in" or
        "shutdown" or "postflight support" or "waypoint" or "takeoff" or "taxi";

    internal string? ProviderLocalId { get; init; }
    internal bool MotionSuspect { get; init; }
    public string? AiTrafficState { get; init; }
}
public enum OriginConfidence { Own, Unverified, ProviderReported, Corroborated, Conflicting }
public enum TrafficLoss { Withdrawn, Expired }
public sealed record InactiveTraffic(string TrackId, DateTimeOffset LastSeenUtc, TrafficLoss Reason);
public sealed record TrafficTarget(AccRadarTrack Track, string? AircraftModel, string PositionProvider,
    OriginConfidence Confidence, IReadOnlyList<string> OriginProviders, DateTimeOffset? RecoveredAtUtc)
{
    public bool MotionSuspect { get; init; }
}

public sealed class TrafficSnapshot
{
    public int MissingPeers { get; }
    public bool HasRecentSweep { get; }
    public DateTimeOffset AsOfUtc { get; }
    public IReadOnlyList<TrafficTarget> Targets { get; }
    public IReadOnlyList<AccRadarTrack> RadarTracks { get; }
    public IReadOnlyList<InactiveTraffic> Inactive { get; }

    internal TrafficSnapshot(DateTimeOffset now, TrafficTarget[] targets, InactiveTraffic[] inactive, bool hasRecentSweep, int missingPeers)
    {
        HasRecentSweep = hasRecentSweep;
        MissingPeers = missingPeers;
        AsOfUtc = now;
        Targets = Array.AsReadOnly(targets);
        RadarTracks = Array.AsReadOnly(targets.Select(t => t.Track).ToArray());
        Inactive = Array.AsReadOnly(inactive);
    }
}

/// <summary>Read again at each seat evaluation, even when the last publisher has stopped.</summary>
public interface ITrafficPicture
{
    TrafficSnapshot Read();
}

/// <summary>One per simulator session. Feed snapshots replace only their own provider.</summary>
public sealed class TrafficPicture(TimeProvider? clock = null) : ITrafficPicture
{
    private const string Native = "SimConnect";
    private const string Own = "SimConnect.User";
    private const string OwnId = "MSFS-USER-AIRCRAFT";
    private static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly object gate = new();
    private sealed record Feed(DateTimeOffset Stamp, Dictionary<string, TrafficSample> Rows, bool Complete);
    private sealed record History(DateTimeOffset Seen, TrafficLoss? Loss, DateTimeOffset? Recovery, DateTimeOffset? RejectThrough = null);
    private readonly Dictionary<string, Feed> feeds = new(Ids);
    private readonly Dictionary<string, History> history = new(Ids);
    private readonly Dictionary<string, DateTimeOffset> identityFloor = new(Ids);
    private TrafficEvidence[] evidence = [];
    private DateTimeOffset sessionFloor = DateTimeOffset.MinValue;

    private SimConnectSession? currentSession;
    private string[] expectedPeers = [];

    internal void ExpectPeers(IEnumerable<string> peers)
    {
        lock (gate) expectedPeers = peers.Select(peer => "Peer." + peer).ToArray();
    }

    /// <summary>Bind once per client. Only this handle may publish for the lifetime of the connection.</summary>
    public SimConnectSession OpenSimConnectSession()
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            // Positions survive reconnect; the previous client's object-number
            // associations do not. Re-key linked rows before accepting new native IDs.
            DetachLinks();
            WithdrawSimConnect(now);
            return currentSession = new SimConnectSession(this, now);
        }
    }

    private static string ExternalId(string provider, string localId) =>
        $"EXT/{provider.Length}/{provider}/{localId}";

    private void DetachLinks(string? objectId = null)
    {
        foreach (var (provider, feed) in feeds)
        {
            if (provider is Native or Own) continue;
            if (objectId != null)
            {
                if (feed.Rows.TryGetValue(objectId, out var linked)) Detach(objectId, linked);
            }
            else
            {
                foreach (var (id, row) in feed.Rows.ToArray()) Detach(id, row);
            }

            void Detach(string id, TrafficSample row)
            {
                if (row.LinkedSimObjectId == null || row.ProviderLocalId == null) return;
                feed.Rows.Remove(id);
                var key = ExternalId(provider, row.ProviderLocalId);
                if (feed.Rows.TryGetValue(key, out var other) && other.Track.UpdatedAtUtc > row.Track.UpdatedAtUtc)
                    return;
                feed.Rows[key] = row with { LinkedSimObjectId = null, Track = row.Track with { TrackId = key } };
            }
        }
    }

    public sealed class SimConnectSession
    {
        private readonly TrafficPicture picture;
        internal DateTimeOffset StartedAt { get; }

        internal SimConnectSession(TrafficPicture picture, DateTimeOffset startedAt)
        {
            this.picture = picture;
            StartedAt = startedAt;
        }

        public void PublishOwn(AccRadarTrack track, string? model = null) =>
            picture.PublishOwn(track, model, this);

        public void ReplaceNearby(DateTimeOffset capturedAt, IReadOnlyList<TrafficSample> rows, bool complete = true) =>
            picture.Replace(Native, capturedAt, rows, this, complete);

        public void Disconnect()
        {
            lock (picture.gate)
            {
                if (!ReferenceEquals(picture.currentSession, this)) return;
                picture.currentSession = null;
                picture.WithdrawSimConnect(picture.time.GetUtcNow());
            }
        }
    }

    // Caller holds gate. Reconcile only after both feeds are gone so shared IDs retain external evidence.
    private void WithdrawSimConnect(DateTimeOffset now)
    {
        feeds.Remove(Own);
        feeds.Remove(Native);
        Reconcile(now, now);
    }

    public void PublishOwn(AccRadarTrack track, string? model = null) =>
        PublishOwn(track, model, null);

    private void PublishOwn(AccRadarTrack track, string? model, SimConnectSession? session)
    {
        if (track.Source == AccTrafficSource.OwnAircraft && Ids.Equals(track.TrackId, OwnId))
            Replace(Own, track.UpdatedAtUtc, [new(track, model)], session);
    }

    public void ReplaceNearby(DateTimeOffset capturedAt, IReadOnlyList<TrafficSample> rows) =>
        Replace(Native, capturedAt, rows);

    /// <summary>Provider-local IDs are isolated by default. Send an empty frame on disconnect.</summary>
    public void ReplaceProvider(string provider, DateTimeOffset capturedAt, IReadOnlyList<TrafficSample> rows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        provider = provider.Trim();
        if (Ids.Equals(provider, Native) || Ids.Equals(provider, Own))
            throw new ArgumentException("Reserved simulator provider.", nameof(provider));
        Replace(provider, capturedAt, rows);
    }

    /// <summary>Full aggregate from trusted identity adapters. Does not refresh position timestamps.</summary>
    public void ReplaceEvidence(IReadOnlyList<TrafficEvidence> rows)
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            evidence = rows.Where(x => TrafficAttribution.Fresh(x.ObservedAt, now)).ToArray();
        }
    }

    /// <summary>Explicit global reset. Invalidates the current client and all providers.</summary>
    public void Reset()
    {
        lock (gate)
        {
            currentSession = null;
            sessionFloor = time.GetUtcNow();
            feeds.Clear();
            history.Clear();
            identityFloor.Clear();
            evidence = [];
        }
    }

    private void Replace(string provider, DateTimeOffset stamp, IReadOnlyList<TrafficSample> rows,
        SimConnectSession? session = null, bool complete = true)
    {
        lock (gate)
        {
            // Compare under the same lock as the write. Legacy standalone callers use no handle.
            if ((provider is Native or Own) && !ReferenceEquals(session, currentSession)) return;
            if (session != null && (stamp < session.StartedAt ||
                (rows.Count > 0 && rows.All(row => row.Track.UpdatedAtUtc < session.StartedAt)))) return;
            var now = time.GetUtcNow();
            feeds.TryGetValue(provider, out var previous);
            if (stamp <= sessionFloor || !TrafficAttribution.Fresh(stamp, now) || (previous != null && stamp <= previous.Stamp)) return;
            Reconcile(now);
            var next = new Dictionary<string, TrafficSample>(Ids);
            foreach (var sample in rows)
            {
                var t = sample.Track;
                if (string.IsNullOrWhiteSpace(t.TrackId)) continue;
                var id = t.TrackId.Trim();
                if (provider != Own)
                {
                    if (t.Source is not (AccTrafficSource.UnclassifiedAircraft or AccTrafficSource.AiAircraft
                        or AccTrafficSource.MultiplayerAircraft)) continue;
                    if (provider == Native)
                    {
                        if (Ids.Equals(id, OwnId) || Ids.Equals(id, "SIM-0") || id.StartsWith("EXT/", StringComparison.OrdinalIgnoreCase)) continue;
                    }
                    else
                    {
                        if (sample.LinkedSimObjectId == 0) continue;
                        id = sample.LinkedSimObjectId is uint obj &&
                            (currentSession == null || t.UpdatedAtUtc >= currentSession.StartedAt) &&
                            (!identityFloor.TryGetValue($"SIM-{obj}", out var minimum) || t.UpdatedAtUtc >= minimum)
                            ? $"SIM-{obj}" : ExternalId(provider, id);
                    }
                }

                // A rejected or regressing row cannot evict a newer good fix or renew its lease.
                if (!next.TryGetValue(id, out var retained) && previous != null &&
                    previous.Rows.TryGetValue(id, out retained) && TrafficAttribution.Fresh(retained.Track.UpdatedAtUtc, now))
                    next[id] = retained;
                if (!Valid(t) || t.UpdatedAtUtc <= sessionFloor || (session != null && t.UpdatedAtUtc < session.StartedAt) ||
                    !TrafficAttribution.Fresh(t.UpdatedAtUtc, now) || t.UpdatedAtUtc > stamp ||
                    (retained != null && retained.Track.UpdatedAtUtc > t.UpdatedAtUtc) ||
                    (history.TryGetValue(id, out var prior) && t.UpdatedAtUtc <= prior.RejectThrough)) continue;
                if (provider == Native && retained != null &&
                    (!Ids.Equals(retained.Track.Callsign, t.Callsign.Trim()) ||
                     (retained.AircraftModel != null && sample.AircraftModel != null &&
                      !Ids.Equals(retained.AircraftModel, sample.AircraftModel))))
                {
                    identityFloor[id] = t.UpdatedAtUtc;
                    DetachLinks(id);
                }
                next[id] = sample with
                {
                    Track = t with { TrackId = id, Callsign = t.Callsign.Trim() },
                    ProviderLocalId = provider is Native or Own ? null : t.TrackId.Trim(),
                    LinkedSimObjectId = id.StartsWith("EXT/", StringComparison.Ordinal) ? null : sample.LinkedSimObjectId,
                    MotionSuspect = retained != null && Discontinuous(retained, t)
                };
            }
            feeds[provider] = new(stamp, next, complete);
            Reconcile(now, stamp);
        }
    }

    // Generous simulation bounds. A jump stays visible but cannot produce a
    // warning until a later consistent fix. Repeated metadata is not a new fix.
    private static bool Discontinuous(TrafficSample prior, AccRadarTrack next)
    {
        var previous = prior.Track;
        var seconds = (next.UpdatedAtUtc - previous.UpdatedAtUtc).TotalSeconds;
        return (seconds <= 0 && prior.MotionSuspect) ||
            !Ids.Equals(previous.Callsign, next.Callsign.Trim()) ||
            AccConflictDetector.DistanceNm(previous.Position, next.Position) > .2 + seconds * 1500 / 3600 ||
            Math.Abs(previous.AltitudeFeet - next.AltitudeFeet) > 200 + seconds * 500 ||
            Math.Abs((previous.GroundSpeedKnots ?? 0) - (next.GroundSpeedKnots ?? 0)) > 40 + seconds * 30;
    }

    private static bool ValidRate(double? rate) => rate == null || double.IsFinite(rate.Value);

    private static bool Valid(AccRadarTrack t) =>
        !string.IsNullOrWhiteSpace(t.Callsign) &&
        t.Position is { Latitude: >= -90 and <= 90, Longitude: >= -180 and <= 180 } &&
        double.IsFinite(t.AltitudeFeet) && ValidRate(t.VerticalSpeedFpm) &&
        double.IsFinite(t.IndicatedAirspeedKnots) && t.IndicatedAirspeedKnots >= 0 &&
        t.TrackDegrees is >= 0 and <= 360 &&
        (t.GroundSpeedKnots is not double gs || (double.IsFinite(gs) && gs >= 0));

    private void Reconcile(DateTimeOffset now, DateTimeOffset? withdrawalStamp = null)
    {
        var active = new HashSet<string>(Ids);
        foreach (var (provider, feed) in feeds.ToArray())
        {
            if (!TrafficAttribution.Fresh(feed.Stamp, now))
            {
                feeds.Remove(provider);
                continue;
            }
            foreach (var (id, sample) in feed.Rows.ToArray())
            {
                var stamp = sample.Track.UpdatedAtUtc;
                if (!TrafficAttribution.Fresh(stamp, now))
                {
                    feed.Rows.Remove(id);
                    continue;
                }
                active.Add(id);
                history.TryGetValue(id, out var old);
                if (old == null || old.Loss != null || stamp > old.Seen)
                    history[id] = new(stamp, null, old?.Loss != null ? now : old?.Recovery, old?.RejectThrough);
            }
        }
        foreach (var (id, last) in history.ToArray())
        {
            if (active.Contains(id)) continue;
            if (now - last.Seen > TimeSpan.FromMinutes(1)) history.Remove(id);
            else if (last.Loss == null)
            {
                var withdrawn = TrafficAttribution.Fresh(last.Seen, now);
                history[id] = last with
                {
                    RejectThrough = withdrawn && withdrawalStamp > last.Seen ? withdrawalStamp : last.Seen,
                    Loss = withdrawn ? TrafficLoss.Withdrawn : TrafficLoss.Expired
                };
            }
        }
        foreach (var id in identityFloor.Keys.Where(id => !history.ContainsKey(id)).ToArray())
            identityFloor.Remove(id);
        evidence = evidence.Where(x => !string.IsNullOrWhiteSpace(x.TrackId) && x.ObservedAt > sessionFloor &&
            (currentSession == null || !x.TrackId.StartsWith("SIM-", StringComparison.OrdinalIgnoreCase) ||
                x.ObservedAt >= currentSession.StartedAt) &&
            (!identityFloor.TryGetValue(x.TrackId, out var floor) || x.ObservedAt >= floor) &&
            TrafficAttribution.Fresh(x.ObservedAt, now) && (!history.TryGetValue(x.TrackId, out var h) ||
                (h.Loss == null && (h.RejectThrough == null || x.ObservedAt > h.RejectThrough)))).ToArray();
    }

    public TrafficSnapshot Read()
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            Reconcile(now);
            var rows = feeds.SelectMany(f => f.Value.Rows.Values.Select(s => (Provider: f.Key, Sample: s)))
                .GroupBy(x => x.Sample.Track.TrackId, Ids).OrderBy(g => g.Key, Ids).ToArray();
            var winners = rows.Select(g => g.OrderByDescending(x => x.Sample.Track.UpdatedAtUtc)
                .ThenByDescending(x => x.Provider == Native).ThenBy(x => x.Provider, Ids).First()).ToArray();
            var nativeProofs = rows.SelectMany(g => g).Where(x => x.Provider == Native &&
                    TrafficSample.KnownAiState(x.Sample.AiTrafficState))
                .Select(x => new TrafficEvidence(x.Sample.Track.TrackId, x.Sample.Track.Callsign,
                    AccTrafficSource.AiAircraft, "SimConnect.AI", x.Sample.Track.UpdatedAtUtc));
            var proofs = evidence.Concat(nativeProofs).Concat(rows.SelectMany(g => g)
                .Where(x => x.Provider != Native && x.Sample.Track.Source is
                    AccTrafficSource.AiAircraft or AccTrafficSource.MultiplayerAircraft)
                .Select(x => new TrafficEvidence(x.Sample.Track.TrackId, x.Sample.Track.Callsign,
                    x.Sample.Track.Source, x.Provider, x.Sample.Track.UpdatedAtUtc)))
                .Where(x => !string.IsNullOrWhiteSpace(x.Provider) && x.Source is
                    AccTrafficSource.AiAircraft or AccTrafficSource.MultiplayerAircraft).ToArray();
            var byId = proofs.ToLookup(x => x.TrackId, Ids);
            var resolved = TrafficAttribution.Resolve(winners.Where(x => x.Provider != Own)
                .Select(x => x.Sample.Track with { Source = AccTrafficSource.UnclassifiedAircraft }), proofs, now)
                .ToDictionary(x => x.TrackId, Ids);
            var targets = winners.Select(x =>
            {
                var id = x.Sample.Track.TrackId;
                var track = x.Provider == Own ? x.Sample.Track : resolved[id];
                var sources = byId[id].Where(p => x.Provider != Own && Ids.Equals(p.Callsign, track.Callsign))
                    .Select(p => p.Provider).Distinct(Ids).Order(Ids).ToArray();
                var confidence = track.Source switch
                {
                    AccTrafficSource.OwnAircraft => OriginConfidence.Own,
                    AccTrafficSource.UnclassifiedAircraft => sources.Length == 0
                        ? OriginConfidence.Unverified : OriginConfidence.Conflicting,
                    _ => sources.Length > 1 ? OriginConfidence.Corroborated : OriginConfidence.ProviderReported
                };
                return new TrafficTarget(track, x.Sample.AircraftModel, x.Provider, confidence,
                    Array.AsReadOnly(sources), history[id].Recovery)
                {
                    MotionSuspect = x.Sample.MotionSuspect
                };
            }).ToArray();
            var inactive = history.Where(x => x.Value.Loss != null)
                .Select(x => new InactiveTraffic(x.Key, x.Value.Seen, x.Value.Loss!.Value)).ToArray();
            int missing = expectedPeers.Count(peer => !feeds.TryGetValue(peer, out var feed) || feed.Rows.Count == 0);
            return new(now, targets, inactive, feeds.TryGetValue(Native, out var scan) && scan.Complete, missing);
        }
    }
}
