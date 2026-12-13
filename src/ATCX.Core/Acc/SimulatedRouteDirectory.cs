namespace ATCX.Core.Acc;

/// <summary>Small configurable route/fix store for simulation. Not an official airway database.</summary>
public sealed class SimulatedRouteDirectory
{
    private readonly IReadOnlyDictionary<string, RouteFix> fixes;
    private readonly IReadOnlyDictionary<string, SimulatedAirway> airways;

    public SimulatedRouteDirectory(IEnumerable<RouteFix> fixes, IEnumerable<SimulatedAirway> airways)
    {
        var fixList = fixes.ToArray();
        var airwayList = airways.ToArray();
        this.fixes = fixList.ToDictionary(x => x.Ident, StringComparer.OrdinalIgnoreCase);
        this.airways = airwayList.ToDictionary(x => x.Ident, StringComparer.OrdinalIgnoreCase);
        foreach (var airway in airwayList)
            if (airway.FixIdents.Count < 2 || airway.FixIdents.Any(x => !this.fixes.ContainsKey(x)))
                throw new ArgumentException($"Airway {airway.Ident} references missing fixes.");
    }

    public RouteFix? FindFix(string ident) => fixes.GetValueOrDefault(ident);
    public SimulatedAirway? FindAirway(string ident) => airways.GetValueOrDefault(ident);
    public IReadOnlyList<RouteFix> GetRouteFixes(string airwayIdent)
    {
        var airway = FindAirway(airwayIdent);
        return airway is null ? [] : airway.FixIdents.Select(x => fixes[x]).ToArray();
    }
}
