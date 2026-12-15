using ATCX.Core.Radio;

namespace ATCX.Core.Airports;

/// <summary>Coverage for the existing searchable seed only; never extrapolate to a territory.</summary>
public static class AviationCoverageInventory
{
    public static IReadOnlyList<AviationCoverage> Report(AviationDataCatalog catalog, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var directory = new DomesticAirportDirectory();
        var rows = new List<AviationCoverage>();
        foreach (var (area, code) in new[]
        {
            (DomesticRegion.MainlandChina, "CN"), (DomesticRegion.HongKong, "HK"),
            (DomesticRegion.Macau, "MO"), (DomesticRegion.Taiwan, "TW")
        })
        {
            // A matching airport name is not evidence for the airways or sector network.
            rows.Add(catalog.Inspect(code, "REGION", AviationLayer.Airway, now));
            rows.Add(catalog.Inspect(code, "REGION", AviationLayer.Sector, now));
            foreach (var airport in directory.GetAll(area))
                foreach (var layer in new[] { AviationLayer.Airport, AviationLayer.Runway,
                    AviationLayer.Taxiway, AviationLayer.Stand, AviationLayer.HoldShort, AviationLayer.Restricted,
                    AviationLayer.Topology, AviationLayer.Sid, AviationLayer.Star, AviationLayer.Approach })
                    rows.Add(catalog.Inspect(code, airport.IcaoCode, layer, now));
        }
        return rows.AsReadOnly();
    }
}
