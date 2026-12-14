namespace ATCX.Core.Acc;

/// <summary>A read-only provider must have associated the simulator object explicitly.
/// A callsign or apparent aircraft type alone cannot establish player identity.</summary>
public sealed record TrafficEvidence(string TrackId, string Callsign, AccTrafficSource Source,
    string Provider, DateTimeOffset ObservedAt);

public static class TrafficAttribution
{
    // Match the host's six-second traffic snapshot lifetime. This is a training heuristic.
    public static bool Fresh(DateTimeOffset stamp, DateTimeOffset now) =>
        stamp <= now && now - stamp <= TimeSpan.FromSeconds(6);

    public static IReadOnlyList<AccRadarTrack> Resolve(IEnumerable<AccRadarTrack> nearby,
        IEnumerable<TrafficEvidence> evidence, DateTimeOffset now)
    {
        var index = evidence.Where(x => !string.IsNullOrWhiteSpace(x.Provider) &&
                !string.IsNullOrWhiteSpace(x.TrackId) && Fresh(x.ObservedAt, now) &&
                x.Source is AccTrafficSource.MultiplayerAircraft or AccTrafficSource.AiAircraft)
            .ToLookup(x => x.TrackId, StringComparer.OrdinalIgnoreCase);
        var tracks = new Dictionary<string, AccRadarTrack>(StringComparer.OrdinalIgnoreCase);
        foreach (var track in nearby)
        {
            if (track.Source != AccTrafficSource.UnclassifiedAircraft ||
                string.IsNullOrWhiteSpace(track.TrackId) || string.IsNullOrWhiteSpace(track.Callsign) ||
                !Fresh(track.UpdatedAtUtc, now)) continue;
            if (tracks.TryGetValue(track.TrackId, out var previous) && previous.UpdatedAtUtc >= track.UpdatedAtUtc)
                continue;
            var origins = index[track.TrackId]
                .Where(x => string.Equals(x.Callsign, track.Callsign, StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Source).Distinct().ToArray();
            tracks[track.TrackId] = origins.Length == 1 ? track with { Source = origins[0] } : track;
        }
        return tracks.Values.ToArray();
    }
}
