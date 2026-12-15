using System.Security.Cryptography;
using System.Text;
using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class CityBoundarySnapshotTests
{
    private const string Fixture = """
        {"type":"FeatureCollection","atcx":{"source":"https://example.org/test","license":"仅测试","version":"1",
        "effectiveUtc":"2026-01-01T00:00:00Z","expiresUtc":"2027-01-01T00:00:00Z","crs":"WGS84"},
        "features":[{"type":"Feature","properties":{"city_id":"CN-110000"},
        "geometry":{"type":"Polygon","coordinates":[[[0,0],[1,0],[1,1],[0,1],[0,0]]]}}]}
        """;

    // Exercise UTF-8 metadata and coordinates split across very short reads.
    private sealed class Fragmented(byte[] source) : MemoryStream(source)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            base.Read(buffer, offset, Math.Min(1, count));
    }

    [Fact]
    public void ReplacingOrTruncatingTheInputCannotMutateTheLoadedSnapshot()
    {
        var stamp = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var bytes = Encoding.UTF8.GetBytes(Fixture);
        using var stream = new Fragmented(bytes);
        var initial = SimulatedCityBoundaryIndex.Load(stream);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), initial.Sha256);
        Assert.Equal("仅测试", initial.License);
        Assert.Equal("CN-110000", initial.Resolve(.5, .5, stamp)?.Id);

        Encoding.UTF8.GetBytes(Fixture.Replace("CN-110000", "CN-370100")).CopyTo(bytes, 0);
        stream.Position = 0;
        var next = SimulatedCityBoundaryIndex.Load(stream);
        Assert.NotEqual(initial.Sha256, next.Sha256);
        Assert.Equal("CN-370100", next.Resolve(.5, .5, stamp)?.Id);
        stream.SetLength(bytes.Length - 1);
        stream.Position = 0;
        Assert.Throws<InvalidDataException>(() => SimulatedCityBoundaryIndex.Load(stream));
        Assert.Equal("CN-110000", initial.Resolve(.5, .5, stamp)?.Id);
        Assert.Equal("CN-370100", next.Resolve(.5, .5, stamp)?.Id);
    }
}
