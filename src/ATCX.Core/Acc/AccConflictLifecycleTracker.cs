namespace ATCX.Core.Acc;

/// <summary>Maintains stable conflict identities, escalation and two-snapshot clear hysteresis.</summary>
public sealed class AccConflictLifecycleTracker
{
    private sealed class State
    {
        public required ConflictAlert Latest { get; set; }
        public required DateTimeOffset FirstSeenUtc { get; init; }
        public required DateTimeOffset LastSeenUtc { get; set; }
        public int MissingSnapshots { get; set; }
    }
    private readonly Dictionary<string, State> active = new(StringComparer.OrdinalIgnoreCase);
    public int ActiveCount => active.Count;

    public IReadOnlyList<ConflictLifecycle> Update(IReadOnlyList<ConflictAlert> alerts, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(alerts);
        nowUtc = nowUtc.ToUniversalTime();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var output = new List<ConflictLifecycle>();
        foreach (var alert in alerts)
        {
            var id = MakeId(alert.TrackIdA ?? alert.CallsignA, alert.TrackIdB ?? alert.CallsignB);
            seen.Add(id);
            var level = Classify(alert);
            if (!active.TryGetValue(id, out var state))
            {
                state = new State { Latest = alert with { Level = level }, FirstSeenUtc = nowUtc, LastSeenUtc = nowUtc };
                active[id] = state;
                output.Add(ToLifecycle(id, state, AccConflictPhase.New, nowUtc));
                continue;
            }
            var previous = state.Latest.Level;
            state.Latest = alert with { Level = level };
            state.LastSeenUtc = nowUtc;
            state.MissingSnapshots = 0;
            output.Add(ToLifecycle(id, state, (int)level > (int)previous ? AccConflictPhase.Escalated : (int)level < (int)previous ? AccConflictPhase.Deescalated : AccConflictPhase.Active, nowUtc));
        }
        foreach (var pair in active.ToArray())
        {
            if (seen.Contains(pair.Key)) continue;
            pair.Value.MissingSnapshots++;
            if (pair.Value.MissingSnapshots < 2) continue;
            output.Add(ToLifecycle(pair.Key, pair.Value, AccConflictPhase.Cleared, nowUtc));
            active.Remove(pair.Key);
        }
        return output;
    }

    public IReadOnlyList<ConflictLifecycle> GetActive(DateTimeOffset nowUtc) =>
        active.Select(x => ToLifecycle(x.Key, x.Value, AccConflictPhase.Active, nowUtc)).ToArray();

    private static AccAlertLevel Classify(ConflictAlert alert)
    {
        var horizontal = alert.VerticalOverlap?.HorizontalNm ?? alert.PredictedHorizontalNm ?? alert.HorizontalNm;
        var vertical = alert.VerticalOverlap?.VerticalFeet ?? alert.PredictedVerticalFeet ?? alert.VerticalFeet;
        var tcpa = alert.VerticalOverlap?.TimeMinutes ?? alert.TimeToClosestPointMinutes ?? 0;
        if (horizontal <= 1 && vertical <= 300 && tcpa <= 1) return AccAlertLevel.Emergency;
        if (horizontal <= 2.5 && vertical <= 500) return AccAlertLevel.Warning;
        if (horizontal <= 5 && vertical <= 1000) return AccAlertLevel.Caution;
        return AccAlertLevel.Information;
    }
    private static string MakeId(string a, string b)
    {
        if (string.Compare(a, b, StringComparison.OrdinalIgnoreCase) > 0) (a, b) = (b, a);
        return $"{a.Length}:{a}{b.Length}:{b}";
    }
    private static ConflictLifecycle ToLifecycle(string id, State state, AccConflictPhase phase, DateTimeOffset now) =>
        new(id, state.Latest.CallsignA, state.Latest.CallsignB, state.Latest.Level, phase,
            state.FirstSeenUtc, state.LastSeenUtc, now - state.FirstSeenUtc, state.Latest);
}
