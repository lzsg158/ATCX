using System.Security.Cryptography;
using System.Text;
using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

// Arbitrary rectangles only. No boundary or aviation data is distributed here.
public sealed class SimulatedCityBoundaryIndexTests
{
    private static readonly DateTimeOffset Start = new(2026,1,1,0,0,0,TimeSpan.Zero);
    private const string Box = "[[110,30],[113,30],[113,33],[110,33],[110,30]]";
    private const string Hole = "[[111,31],[112,31],[112,32],[111,32],[111,31]]";
    private const string Next = "[[113,30],[115,30],[115,33],[113,33],[113,30]]";
    private const string Island = "[[118,30],[119,30],[119,31],[118,31],[118,30]]";
    private static string Feature(string id, string ring, string type = "Polygon") =>
        $$$"""{"type":"Feature","properties":{"city_id":"{{{id}}}"},"geometry":{"type":"{{{type}}}","coordinates":[{{{ring}}}]}}""";
    private static string FileText(params string[] rows) =>
        $$$"""
        {"type":"FeatureCollection","atcx":{"version":"test1","source":"https://example.org/test","license":"Synthetic",
        "crs":"WGS84","effectiveUtc":"2026-01-01T00:00:00Z","expiresUtc":"2027-01-01T00:00:00Z"},
        "features":[{{{string.Join(",",rows)}}}]}
        """;
    private static SimulatedCityBoundaryIndex Read(string text) =>
        SimulatedCityBoundaryIndex.Load(new MemoryStream(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void CurrentUniqueInteriorOnlyWithDigestAndCoverage()
    {
        var text = FileText(Feature("CN-110000",Box),Feature("CN-370100",Next));
        var data = Read(text);
        Assert.Equal(2,data.CityCount);
        Assert.Equal(718,data.MissingCityIds.Count);
        Assert.Contains("HK-810000",data.MissingCityIds);
        Assert.DoesNotContain("CN-110000",data.MissingCityIds);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),data.Sha256);
        Assert.Equal("test1",data.Version);
        Assert.Equal("CN-110000",data.Resolve(31,112,Start)?.Id);
        Assert.Equal("CN-370100",data.Resolve(31,114,Start.AddYears(1).AddTicks(-1))?.Id);
        Assert.Null(data.Resolve(31,113,Start)); // shared edge
        Assert.Null(data.Resolve(30,110,Start)); // vertex
        Assert.Null(data.Resolve(31,115.00001,Start)); // no nearest fallback
        Assert.Null(data.Resolve(31,112,Start.AddTicks(-1)));
        Assert.Null(data.Resolve(31,112,Start.AddYears(1)));
        Assert.Null(data.Resolve(double.NaN,112,Start));
        Assert.Null(data.Resolve(31,double.PositiveInfinity,Start));
    }

    [Fact]
    public void HoleAndIslandMatchExactlyButAmbiguousParentChildNeverChooseByOrder()
    {
        var parent = Feature("CN-130100",$"[{Box},{Hole}],[{Island}]","MultiPolygon");
        var child = Feature("CN-130181",Hole);
        var data = Read(FileText(parent,child));
        Assert.Equal("CN-130100",data.Resolve(30.5,118.5,Start)?.Id);
        Assert.Equal("CN-130181",data.Resolve(31.5,111.5,Start)?.Id);
        Assert.Null(data.Resolve(31.5,111,Start));
        Assert.Null(Read(FileText(parent)).Resolve(31.5,111.5,Start));
        var whole = Feature("CN-130100",Box);
        Assert.Null(Read(FileText(whole,child)).Resolve(31.5,111.5,Start));
        Assert.Null(Read(FileText(child,whole)).Resolve(31.5,111.5,Start));
    }

    [Fact]
    public void SyntheticGridRoundTripsEveryStableRosterKeyWithoutClaimingGeographicCoverage()
    {
        var roster = SimulatedCityDirectory.LoadDefault().Cities;
        var rows = roster.Select((city,i) =>
        {
            var x = 80+i%30; var y = 20+i/30;
            return Feature(city.Id,FormattableString.Invariant($"[[{x},{y}],[{x+1},{y}],[{x+1},{y+1}],[{x},{y+1}],[{x},{y}]]"));
        });
        var index = Read(FileText(rows.ToArray()));
        Assert.Equal(720,index.CityCount);
        Assert.Empty(index.MissingCityIds);
        for (var i = 0; i < roster.Count; i++)
            Assert.Equal(roster[i].Id,index.Resolve(20.5+i/30,80.5+i%30,Start)?.Id);
    }

    [Theory]
    [InlineData("CN-110000","cn-110000")]
    [InlineData("CN-110000","CN-999999")]
    [InlineData("CN-110000","北京市")]
    [InlineData("WGS84","GCJ02")]
    [InlineData("https://example.org/test","file:///legacy.csv")]
    [InlineData("https://example.org/test","https://test:password@example.org/")]
    [InlineData("Synthetic","")]
    [InlineData("test1"," ")]
    [InlineData("2027-01-01","2025-12-31")]
    [InlineData("00:00:00Z","00:00:00")]
    [InlineData("Polygon","LineString")]
    [InlineData("\"city_id\":","\"city_id\":\"CN-110000\",\"city_id\":")]
    [InlineData("\"features\":","\"frequency\":120,\"features\":")]
    [InlineData("[110,30]","[110,30,5]")]
    [InlineData("[110,30]","[110,91]")]
    [InlineData("[110,30]","[1e900,30]")]
    public void RefusesUnknownMisboundOrMalformedContent(string before,string after)
    {
        var text = FileText(Feature("CN-110000",Box)).Replace(before,after);
        Assert.Throws<InvalidDataException>(()=>Read(text));
    }

    [Theory]
    [InlineData("[[110,30],[113,30],[113,33],[110,31]]")]
    [InlineData("[[110,30],[113,30],[112,30],[110,30]]")]
    [InlineData("[[110,30],[113,33],[110,33],[112,30],[110,30]]")]
    [InlineData("[[110,30],[113,30],[112,30],[113,33],[110,33],[110,30]]")]
    [InlineData("[[110,30],[113,30],[113,33],[113,30],[110,30]]")]
    [InlineData("[[179,30],[-179,30],[-179,33],[179,33],[179,30]]")]
    public void DamagedRingsInvalidateWholePackage(string damaged)
    {
        Assert.Throws<InvalidDataException>(()=>Read(FileText(Feature("CN-370100",Next),Feature("CN-110000",damaged))));
    }

    [Fact]
    public void NoDuplicateCitiesOutlyingHolesOrOverlappingParts()
    {
        Assert.Throws<InvalidDataException>(()=>Read(FileText()));
        Assert.Throws<InvalidDataException>(()=>Read(FileText(Feature("CN-110000",Box),Feature("CN-110000",Next))));
        Assert.Throws<InvalidDataException>(()=>Read(FileText(Feature("CN-110000",$"{Box},{Island}"))));
        Assert.Throws<InvalidDataException>(()=>Read(FileText(Feature("CN-110000",$"{Box},{Hole},{Hole}"))));
        Assert.Throws<InvalidDataException>(()=>Read(FileText(Feature("CN-110000",$"[{Box}],[{Hole}]","MultiPolygon"))));
    }
}
