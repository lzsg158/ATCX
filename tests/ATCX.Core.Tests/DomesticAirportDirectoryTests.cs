using ATCX.Core.Airports;
using ATCX.Core.Radio;
using Xunit;

namespace ATCX.Core.Tests;

public class DomesticAirportDirectoryTests
{
    private readonly DomesticAirportDirectory directory = new();

    [Theory]
    [InlineData("ZBAA", "PEK", "北京首都国际机场")]
    [InlineData("PKX", "ZBAD", "北京大兴国际机场")]
    [InlineData("ZSJN", "TNA", "济南遥墙国际机场")]
    [InlineData("PVG", "ZSPD", "上海浦东国际机场")]
    [InlineData("VHHH", "HKG", "香港国际机场")]
    [InlineData("MFM", "VMMC", "澳门国际机场")]
    [InlineData("TPE", "RCTP", "台湾桃园国际机场")]
    public void FindsAirportByEitherIcaoOrIataCode(string first, string second, string expectedName)
    {
        Assert.Equal(expectedName, directory.Find(first)!.NameZh);
        Assert.Equal(expectedName, directory.Find(second)!.NameZh);
    }

    [Theory]
    [InlineData(DomesticRegion.MainlandChina)]
    [InlineData(DomesticRegion.HongKong)]
    [InlineData(DomesticRegion.Macau)]
    [InlineData(DomesticRegion.Taiwan)]
    public void EveryDomesticRegionHasAirportRecords(DomesticRegion region)
    {
        Assert.NotEmpty(directory.GetAll(region));
        Assert.All(directory.GetAll(region), x => Assert.Equal(region, x.Region));
    }

    [Fact]
    public void AirportCodesAreUnique()
    {
        var all = directory.GetAll();
        Assert.Equal(all.Count, all.Select(x => x.IcaoCode).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(all.Count, all.Select(x => x.IataCode).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void SearchSupportsChineseCityAndAirportCodes()
    {
        Assert.Contains(directory.Search("广州"), x => x.IcaoCode == "ZGGG");
        Assert.Contains(directory.Search("CAN"), x => x.NameZh == "广州白云国际机场");
        Assert.Contains(directory.Search("Hong Kong"), x => x.Region == DomesticRegion.HongKong);
    }

    [Fact]
    public void UnknownOrEmptyCodeReturnsNull()
    {
        Assert.Null(directory.Find("XXXX"));
        Assert.Null(directory.Find(null));
    }
}
