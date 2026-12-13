namespace ATCX.Core.Acc;

/// <summary>Tracks controller-reviewed sector handoffs; no clearance or radio transmission is issued.</summary>
public sealed class AccHandoffCoordinator
{
    private readonly Dictionary<string, HandoffWorkflow> workflows = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<HandoffWorkflow> UpdateRecommendations(IReadOnlyList<HandoffRecommendation> recommendations, DateTimeOffset nowUtc)
    {
        foreach (var item in recommendations)
        {
            if (workflows.TryGetValue(item.Callsign, out var existing) &&
                existing.ToSectorId.Equals(item.ToSectorId, StringComparison.OrdinalIgnoreCase) &&
                existing.Status is AccHandoffStatus.Pending or AccHandoffStatus.Accepted or AccHandoffStatus.Completed or AccHandoffStatus.Rejected) continue;
            workflows[item.Callsign] = new HandoffWorkflow(item.Callsign, item.FromSectorId, item.ToSectorId,
                item.Frequency, AccHandoffStatus.Pending, nowUtc, nowUtc, item.Message);
        }
        return GetAll();
    }
    public bool TrySetStatus(string callsign, AccHandoffStatus status, DateTimeOffset nowUtc)
    {
        if (!workflows.TryGetValue(callsign, out var current)) return false;
        if (current.Status is AccHandoffStatus.Completed or AccHandoffStatus.Rejected) return false;
        if (status == AccHandoffStatus.Accepted && current.Status != AccHandoffStatus.Pending) return false;
        if (status == AccHandoffStatus.Completed && current.Status != AccHandoffStatus.Accepted) return false;
        if (status == AccHandoffStatus.Rejected && current.Status != AccHandoffStatus.Pending) return false;
        workflows[callsign] = current with { Status = status, UpdatedAtUtc = nowUtc };
        return true;
    }
    public IReadOnlyList<HandoffWorkflow> GetAll() => workflows.Values.OrderBy(x => x.Status).ThenBy(x => x.CreatedAtUtc).ToArray();
}
