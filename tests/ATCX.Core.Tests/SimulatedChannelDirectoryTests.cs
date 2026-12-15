using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ATCX.Core.Acc;
using ATCX.Core.Airports;
using ATCX.Core.Radio;
using Xunit;

namespace ATCX.Core.Tests;

/// <summary>All identifiers are internal ATCX simulation labels, never radio settings.</summary>
public sealed class SimulatedChannelDirectoryTests
{
    private const string Header = "city_id,region,province,city,level,parent,slot\n";
    private const string Beijing = "CN-110000,CN,北京市,北京市,直辖市,北京市,1204\n";
    private const string Jinan = "CN-370100,CN,山东省,济南市,地级市,山东省,1285\n";

    private static SimulatedCityDirectory Read(string rows) =>
        SimulatedCityDirectory.Parse(new StringReader(Header + rows));

    [Fact]
    public void EntireCityAndAirportRangesHaveNoOverlapOrNumericAliases()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var slot = 0; slot < 1600; ++slot)
            Check(SimulatedChannelAllocator.City(slot), 3, 160000 + slot * 25);
        for (var slot = 0; slot < 26666; ++slot)
            Check(SimulatedChannelAllocator.Airport(slot), 5, 200000 + slot * 30);

        Assert.Equal(138130, seen.Count);

        void Check(IReadOnlyList<string> labels, int count, int first)
        {
            Assert.Equal(count, labels.Count);
            for (var i = 0; i < count; ++i)
            {
                int value = first + 5 * i;
                string expected = FormattableString.Invariant($"SIM-{value / 1000:D3}.{value % 1000:D3}");
                Assert.Equal(expected, labels[i]);
                Assert.True(seen.Add(labels[i]), labels[i]);
                Assert.False(RadioFrequency.TryParse(labels[i], out _));
                Assert.False(RadioFrequency.TryParse(labels[i][4..], out _));
            }
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    [InlineData(26666)]
    public void InvalidSlotsCannotWrapOrStealAnotherLabel(int slot)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SimulatedChannelAllocator.City(slot));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimulatedChannelAllocator.Airport(slot));
    }

    [Fact]
    public void CityCannotRunIntoTheAirportPool() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => SimulatedChannelAllocator.City(1600));

    [Fact]
    public void SlotsSurviveCityReorderAndNonEnglishNumberFormatting()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = culture;
            var before = Read(Beijing + Jinan);
            var after = Read(Jinan + Beijing);
            foreach (var city in before.Cities)
                Assert.Equal(city.Channels.ToArray(), after.FindById(city.Id)!.Channels.ToArray());
            Assert.Equal("SIM-190.105", after.FindById("cn-110000")!.Channels[1]);
            Assert.Equal("SIM-192.125", after.FindById("CN-370100")!.Channels[0]);
            Assert.Equal("SIM-200.050", SimulatedChannelAllocator.Airport(1)[4]);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData("CN-370100,CN,山东省,济南市,地级市,山东省,1204")]
    [InlineData("CN-110000,CN,北京市,北京市,直辖市,北京市,5")]
    [InlineData("CN-370100,CN,山东省,济南市,地级市,山东省,-1")]
    [InlineData("CN-370100,CN,山东省,济南市,地级市,山东省,1600")]
    [InlineData("CN-370100,CN,山东省,济南市,地级市,山东省,not-a-slot")]
    public void DuplicateIdentityDuplicateChannelOrInvalidSlotRejectsWholeRoster(string badRow) =>
        Assert.Throws<InvalidDataException>(() => Read(Beijing + badRow + "\n"));

    [Fact]
    public void EmbeddedRosterHasCityEvidenceAndThreeChannelsPerEntryAcrossFourRegions()
    {
        var cities = SimulatedCityDirectory.LoadDefault();
        // Keep the v1 identity-to-slot map stable across reordering and label edits.
        // Review the change to the original assignments explicitly if the roster is revised.
        Assert.Equal(720, cities.Cities.Count);
        var snapshot = string.Concat(cities.Cities.OrderBy(x => x.Id, StringComparer.Ordinal)
            .Select(x => FormattableString.Invariant($"{x.Id},{x.Slot}\n")));
        Assert.Equal("7E122941DA7B501F6CE2330AF33D424531BB36735C21B24613AE494458ADF3DB",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot))));
        Assert.Equal(new[] { "CN", "HK", "MO", "TW" }, cities.Cities.Select(x => x.Region).Distinct().Order().ToArray());
        Assert.Equal(cities.Cities.Count, cities.Cities.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(3 * cities.Cities.Count, cities.Cities.SelectMany(x => x.Channels).Distinct().Count());
        Assert.All(cities.Cities, c =>
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Name));
            Assert.False(string.IsNullOrWhiteSpace(c.Province));
            Assert.False(string.IsNullOrWhiteSpace(c.Level));
            Assert.Equal(SimulatedChannelAllocator.City(c.Slot).ToArray(), c.Channels.ToArray());
        });
        Assert.Equal("SIM-190.105", cities.FindById("CN-110000")!.Channels[1]);
        Assert.Equal("SIM-192.125", cities.FindById("CN-370100")!.Channels[0]);
        Assert.Equal("廊坊市", cities.FindById("CN-131000")!.Name);
        Assert.Equal("沧州市", cities.FindById("CN-130900")!.Name);
        Assert.Equal("乐陵市", cities.FindById("CN-371481")!.Name);
        Assert.NotNull(cities.FindById("HK-810000"));
        Assert.NotNull(cities.FindById("MO-820000"));
        Assert.NotNull(cities.FindById("TW-001"));
        Assert.Null(cities.FindById("CN-999999"));
        Assert.Null(cities.FindById("ZBAD"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("CN-110000,HK,北京市,北京市,直辖市,,1204")]
    [InlineData("CN-110000,CN,北京市,北京市,直辖市,,1204,extra")]
    [InlineData("CN-110000,CN,北京市,,直辖市,,1204")]
    [InlineData("CN-110000,CN,北京市,北京市,直辖市,,1204.0")]
    [InlineData("CN-110000,CN,北京市,北京市,直辖市,,SIM-190.100")]
    public void CorruptOrEmptyRosterCannotSynthesizeAValidEntry(string row) =>
        Assert.Throws<InvalidDataException>(() => Read(row));

    [Fact]
    public void ACityWithoutAnAirportRetainsChannelsButCreatesNoAirport()
    {
        var city = Read("CN-371481,CN,山东省,乐陵市,县级市,德州市,5\n").FindById("CN-371481");
        var airports = new SimulatedAirportChannelDirectory(new[] { "ZBAD", "ZSJN" });
        Assert.NotNull(city);
        Assert.Equal(3, city.Channels.Count);
        Assert.Null(airports.Find(city.Id));
        Assert.Null(airports.Find(city.Name));
        Assert.Null(airports.Find(null));
        Assert.Null(airports.Find("XXXX"));
        Assert.Equal(2, airports.GetAll().Count);
    }

    [Fact]
    public void ExampleAirportSeatsUseSpecificSlotsAndCannotShareCityOrSiblingChannels()
    {
        var airports = new SimulatedAirportChannelDirectory();
        var daxing = airports.Find(" zbad ");
        var jinan = airports.Find("ZSJN");
        Assert.NotNull(daxing);
        Assert.NotNull(jinan);
        Assert.Equal(new[] { "SIM-200.000", "SIM-200.005", "SIM-200.010", "SIM-200.015", "SIM-200.020" }, Seats(daxing));
        Assert.Equal(new[] { "SIM-200.030", "SIM-200.035", "SIM-200.040", "SIM-200.045", "SIM-200.050" }, Seats(jinan));
        Assert.NotNull(airports.Find("ZBAA"));
        Assert.NotEqual(daxing.Tower, airports.Find("ZBAA")!.Tower);
        var all = airports.GetAll();
        Assert.Equal("北京大兴", daxing.NameZh);
        Assert.Equal("济南遥墙", jinan.NameZh);
        Assert.Equal("三沙永兴", airports.Find("SIM-CN-YX")!.NameZh);
        Assert.NotNull(airports.Find("VHHH"));
        Assert.NotNull(airports.Find("VMMC"));
        Assert.NotNull(airports.Find("RCTP"));
        Assert.True(all.Count >= 289);
        // New airport IDs may be appended but cannot displace published v1 slots.
        var ledger = string.Concat(all.Take(289).Select(x => x.AirportId + "\n"));
        Assert.Equal("EDB3E6CCD8053E60A33DDD98B0F2F8EB60108A8C956D85F3B018F515E262799D",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ledger))));
        Assert.Equal(all.Count * 5, all.SelectMany(Seats).Distinct().Count());
        Assert.All(all, x => Assert.Equal(SimulatedChannelAllocator.Airport(x.Slot).ToArray(), Seats(x)));
    }

    private static string[] Seats(SimulatedAirportChannels x) =>
        [x.Delivery, x.Ground, x.Tower, x.Departure, x.Approach];

    [Fact]
    public void RefreshIsAppendOnlyAndNeverCopiesExternalFrequencyRecords()
    {
        NationalAirportRecord Airport(string id, string country = "CN", bool closed = false, string type = "small_airport") =>
            new(id, id, null, id, type, null, country, country, new GeoPoint(0, 0), null, closed);
        NationalAirportRecord[] rows =
        [
            Airport("ZSJN"), Airport("QA02"), Airport("QA01"), Airport("QA03", "US"),
            Airport("QA04", closed: true), Airport("QA05", type: "heliport")
        ];
        NationalAirportDataset Dataset(IEnumerable<NationalAirportRecord> records) =>
            new(records.ToArray(), [], [new NationalFrequencyRecord("QA02", "TWR", null, 123.456)], []);
        var seed = new SimulatedAirportChannelDirectory(new[] { "ZBAD", "ZSJN" });
        var first = seed.WithDataset(Dataset(rows));
        var reversed = seed.WithDataset(Dataset(rows.Reverse()));
        var refreshed = first.WithDataset(Dataset([Airport("QA00")]));
        Assert.Equal(2, seed.GetAll().Count);
        Assert.Equal(4, first.GetAll().Count);
        Assert.Equal(5, refreshed.GetAll().Count);
        foreach (var record in first.GetAll())
        {
            Assert.Equal(record, reversed.Find(record.AirportId));
            Assert.Equal(record, refreshed.Find(record.AirportId));
        }
        Assert.Equal(seed.Find("ZSJN"), first.Find("ZSJN"));
        Assert.Equal("SIM-200.100", first.Find("QA02")!.Tower);
        Assert.Null(first.Find("QA03"));
        Assert.Null(first.Find("QA04"));
        Assert.Null(first.Find("QA05"));
    }

    [Theory]
    [InlineData(" zbad ")]
    [InlineData("")]
    [InlineData("123.456")]
    public void DuplicateOrMalformedAirportIdentityIsRejected(string id) =>
        Assert.ThrowsAny<ArgumentException>(() => new SimulatedAirportChannelDirectory(new[] { "ZBAD", id }));
}
