using ATCX.Core.Airports;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class AviationCoverageInventoryTests
{
    [Theory]
    [InlineData("CN", "ZBAD")]
    [InlineData("CN", "ZSJN")]
    [InlineData("HK", "VHHH")]
    [InlineData("MO", "VMMC")]
    [InlineData("TW", "RCTP")]
    public void ASearchableAirportDoesNotPromoteAnUnverifiedLayer(string area, string airport)
    {
        var rows = AviationCoverageInventory.Report(new AviationDataCatalog(), DateTimeOffset.UnixEpoch);
        var site = rows.Where(r => r.Region == area && r.Airport == airport).ToArray();
        Assert.Equal(10, site.Length);
        Assert.Equal(10, site.Select(r => r.Layer).Distinct().Count());
        Assert.Contains(rows, r => r.Region == area && r.Airport == "REGION" && r.Layer == AviationLayer.Airway);
        Assert.Contains(rows, r => r.Region == area && r.Airport == "REGION" && r.Layer == AviationLayer.Sector);
        Assert.All(rows, r =>
        {
            Assert.Null(r.Active);
            Assert.False(r.UsableForSimulation);
            Assert.Equal(AviationDataStatus.Missing, r.Status);
        });
    }
}
