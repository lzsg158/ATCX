using ATCX.Core.Acc;
using ATCX.Core.Airports;
using Xunit;

namespace ATCX.Core.Tests;

public class NationalCoverageTests
{
    [Fact]
    public void CsvImporterFiltersAllFourDomesticRegionsAndJoinsRelatedData()
    {
        const string airports = "id,ident,type,name,latitude_deg,longitude_deg,elevation_ft,iso_country,iso_region,municipality,icao_code,iata_code\n" +
            "1,ZBAA,large_airport,Beijing Capital,40.08,116.58,116,CN,CN-11,Beijing,ZBAA,PEK\n" +
            "2,VHHH,large_airport,Hong Kong,22.31,113.91,28,HK,HK-HK,Hong Kong,VHHH,HKG\n" +
            "3,VMMC,medium_airport,Macau,22.15,113.59,20,MO,MO-MO,Macau,VMMC,MFM\n" +
            "4,RCTP,large_airport,Taoyuan,25.08,121.23,106,TW,TW-TAO,Taoyuan,RCTP,TPE\n" +
            "5,KJFK,large_airport,JFK,40.64,-73.78,13,US,US-NY,New York,KJFK,JFK\n";
        const string runways = "id,airport_ref,airport_ident,length_ft,width_ft,surface,closed,le_ident,he_ident,le_heading_degT,he_heading_degT\n" +
            "1,1,ZBAA,3800,60,ASP,0,18L,36R,180,0\n" +
            "2,2,VHHH,3800,60,ASP,0,07L,25R,70,250\n";
        const string frequencies = "id,airport_ref,airport_ident,type,description,frequency_mhz\n" +
            "1,1,ZBAA,TWR,Tower,118.500\n" +
            "2,2,VHHH,APP,Approach,119.100\n";
        const string navaids = "id,ident,name,type,frequency_khz,latitude_deg,longitude_deg,iso_country,associated_airport\n" +
            "1,BJS,Beijing VOR,VOR,112300,40.0,116.0,CN,ZBAA\n" +
            "2,HKG,Hong Kong VOR,VOR,113000,22.0,114.0,HK,VHHH\n" +
            "3,JFK,JFK VOR,VOR,115000,40.0,-73.0,US,KJFK\n";

        var data = new OurAirportsCsvImporter().Import(
            new StringReader(airports), new StringReader(runways),
            new StringReader(frequencies), new StringReader(navaids));

        Assert.Equal(4, data.Airports.Count);
        Assert.Equal(new[] { "CN", "HK", "MO", "TW" }, data.Airports.Select(x => x.CountryCode).Order().ToArray());
        Assert.Equal(2, data.Runways.Count);
        Assert.Equal(2, data.Frequencies.Count);
        Assert.Equal(2, data.Navaids.Count);
        Assert.Single(data.GetRunways("ZBAA"));
        Assert.Single(data.GetFrequencies("VHHH"));
    }

    [Fact]
    public void NationalAirspaceBuilderCreatesAllThreeAltitudeBandsForEveryRegion()
    {
        var points = new[]
        {
            new NationalAirportPoint("ZBAA", "CN", new GeoPoint(40, 116)),
            new NationalAirportPoint("ZSPD", "CN", new GeoPoint(31, 121)),
            new NationalAirportPoint("VHHH", "HK", new GeoPoint(22, 114)),
            new NationalAirportPoint("VMMC", "MO", new GeoPoint(22, 113)),
            new NationalAirportPoint("RCTP", "TW", new GeoPoint(25, 121))
        };

        var result = new NationalAirspaceBuilder().Build(points, gridCellDegrees: 5);

        Assert.NotEmpty(result.Sectors);
        Assert.Contains(result.Sectors, x => x.Id.StartsWith("CN-", StringComparison.Ordinal));
        Assert.Contains(result.Sectors, x => x.Id.StartsWith("HK-", StringComparison.Ordinal));
        Assert.Contains(result.Sectors, x => x.Id.StartsWith("MO-", StringComparison.Ordinal));
        Assert.Contains(result.Sectors, x => x.Id.StartsWith("TW-", StringComparison.Ordinal));
        Assert.Contains(result.Sectors, x => x.Band == AccAltitudeBand.Low);
        Assert.Contains(result.Sectors, x => x.Band == AccAltitudeBand.High);
        Assert.Contains(result.Sectors, x => x.Band == AccAltitudeBand.Upper);
        Assert.All(result.Sectors, x => Assert.StartsWith("SIM-ACC-", x.CenterId));
        Assert.Contains("Synthetic", result.DataClassification);
    }

    [Fact]
    public void NationalAirspaceBuilderRejectsEmptyOrInvalidGrid()
    {
        Assert.Throws<ArgumentException>(() => new NationalAirspaceBuilder().Build([]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new NationalAirspaceBuilder().Build(
            new[] { new NationalAirportPoint("ZBAA", "CN", new GeoPoint(40, 116)) }, 0));
    }

    [Fact]
    public void NationalAirspaceGridCoversImportedAirportCoordinates()
    {
        var points = new[]
        {
            new NationalAirportPoint("A", "CN", new GeoPoint(18.5, 73.2)),
            new NationalAirportPoint("B", "CN", new GeoPoint(53.5, 134.8))
        };
        var result = new NationalAirspaceBuilder().Build(points, 5);
        Assert.True(result.RegionBounds["CN"].South <= 18.5);
        Assert.True(result.RegionBounds["CN"].North >= 53.5);
        Assert.True(result.RegionBounds["CN"].West <= 73.2);
        Assert.True(result.RegionBounds["CN"].East >= 134.8);
    }
}
