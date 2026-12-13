namespace ATCX.Core.Acc;

/// <summary>Produces controller review prompts only; it never selects or transmits a clearance.</summary>
public sealed class AccControlAdvisor
{
    public IReadOnlyList<AccControlAdvisory> Build(IReadOnlyList<ConflictLifecycle> conflicts)
    {
        ArgumentNullException.ThrowIfNull(conflicts);
        return conflicts.Where(x => x.Phase is AccConflictPhase.New or AccConflictPhase.Escalated or AccConflictPhase.Active)
            .Where(x => (int)x.Level >= (int)AccAlertLevel.Caution)
            .OrderByDescending(x => x.Level)
            .Select(x => new AccControlAdvisory(x.CallsignA, x.CallsignB, x.Level,
                $"{x.CallsignA}/{x.CallsignB}: review separation options; verify traffic, route and pilot response.",
                new[] { "Review a speed adjustment", "Review a heading/vector change", "Review an altitude change", "Maintain monitoring and reassess" }))
            .ToArray();
    }
}
