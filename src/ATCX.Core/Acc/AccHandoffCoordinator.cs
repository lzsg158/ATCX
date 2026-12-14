namespace ATCX.Core.Acc;

/// <summary>Tracks controller-reviewed sector handoffs; no clearance or radio transmission is issued.</summary>
public sealed class AccHandoffCoordinator
{
    private readonly Dictionary<string, HandoffWorkflow> workflows = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<HandoffWorkflow> UpdateRecommendations(IReadOnlyList<HandoffRecommendation> recommendations, DateTimeOffset nowUtc)
    {
        foreach (var item in recommendations)
        {
            var key = item.TrackId ?? item.Callsign;
            if (workflows.TryGetValue(key, out var existing) &&
                existing.ToSectorId.Equals(item.ToSectorId, StringComparison.OrdinalIgnoreCase) &&
                existing.Status is AccHandoffStatus.Pending or AccHandoffStatus.Accepted or AccHandoffStatus.Completed or AccHandoffStatus.Rejected) continue;
            workflows[key] = new HandoffWorkflow(item.Callsign, item.FromSectorId, item.ToSectorId,
                item.Frequency, AccHandoffStatus.Pending, nowUtc, nowUtc, item.Message) { TrackId = item.TrackId };
        }
        return GetAll();
    }
    internal void Reconcile(IReadOnlyList<AccRadarTrack> active, IReadOnlyDictionary<string, string> currentSectors)
    {
        foreach (var id in workflows.Keys.Where(id => !currentSectors.ContainsKey(id)).ToArray())
            workflows.Remove(id);
        foreach (var track in active)
            if (workflows.TryGetValue(track.TrackId, out var prior) && prior.Callsign != track.Callsign)
                workflows[track.TrackId] = prior with { Callsign = track.Callsign };
    }

    public bool TrySetStatus(string callsign, AccHandoffStatus status, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(callsign) || !Enum.IsDefined(status) || status == AccHandoffStatus.Pending)
            return false;
        var matches = workflows.Where(pair => callsign.StartsWith('#')
            ? string.Equals(pair.Value.TrackId, callsign[1..], StringComparison.OrdinalIgnoreCase)
            : string.Equals(pair.Value.Callsign, callsign, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matches.Length != 1) return false;
        var (key, current) = matches[0];
        if (nowUtc < current.UpdatedAtUtc) return false;
        if (current.Status is AccHandoffStatus.Completed or AccHandoffStatus.Rejected) return false;
        if (status == AccHandoffStatus.Accepted && current.Status != AccHandoffStatus.Pending) return false;
        if (status == AccHandoffStatus.Completed && current.Status != AccHandoffStatus.Accepted) return false;
        if (status == AccHandoffStatus.Rejected && current.Status != AccHandoffStatus.Pending) return false;
        workflows[key] = current with { Status = status, UpdatedAtUtc = nowUtc };
        return true;
    }
    public IReadOnlyList<HandoffWorkflow> GetAll() => workflows.Values.OrderBy(x => x.Status).ThenBy(x => x.CreatedAtUtc).ToArray();
}
