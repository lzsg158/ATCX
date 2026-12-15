using ATCX.Core.Airports;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class AirportGroundGeoJsonImporterTests
{
    private const string GeoJson = """
    {
      "type": "FeatureCollection",
      "features": [
        { "type": "Feature", "id": "TWY-A",
          "properties": { "feature_kind": "taxiway", "name": "A", "surface": "asphalt" },
          "geometry": { "type": "LineString", "coordinates": [[116.4,39.5],[116.401,39.501]] } },
        { "type": "Feature", "id": "HS-A",
          "properties": { "feature_kind": "hold_short_point", "name": "A1" },
          "geometry": { "type": "Point", "coordinates": [116.402,39.502] } },
        { "type": "Feature", "id": "RAMP-1",
          "properties": { "feature_kind": "restricted_area", "name": "Restricted" },
          "geometry": { "type": "Polygon", "coordinates": [[[116.39,39.49],[116.41,39.49],[116.41,39.51],[116.39,39.51],[116.39,39.49]]] } }
      ]
    }
    """;

    private static AirportGroundDataset Import(string json = GeoJson) =>
        new AirportGroundGeoJsonImporter().Import("zbad", json, "test-v1",
            "synthetic test fixture", "test://fixture", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddDays(30), DateTimeOffset.UnixEpoch.AddDays(1));

    [Fact]
    public void ImportsExplicitGeometryAndPreservesProvenanceAsUnverified()
    {
        var dataset = Import();
        Assert.Equal("ZBAD", dataset.AirportIcao);
        Assert.Equal(3, dataset.Features.Count);
        Assert.Equal(AirportFeatureKind.Taxiway, dataset.Features[0].Kind);
        Assert.Equal(39.5, dataset.Features[0].Geometry[0].Latitude, 6);
        Assert.Equal(116.4, dataset.Features[0].Geometry[0].Longitude, 6);
        Assert.Equal(AirportFeatureKind.HoldShortPoint, dataset.Features[1].Kind);
        Assert.Equal(AirportDataTrust.ImportedUnverified, dataset.Provenance.Trust);
        Assert.False(dataset.IsOperationallyTrusted(DateTimeOffset.UnixEpoch.AddDays(2)));
    }

    [Fact]
    public void RejectsDuplicateFeatureIds()
    {
        var duplicate = GeoJson.Replace("\"HS-A\"", "\"TWY-A\"", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => Import(duplicate));
    }

    [Fact]
    public void RejectsOutOfRangeCoordinates()
    {
        var invalid = GeoJson.Replace("116.4,39.5", "220,39.5", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => Import(invalid));
    }

    [Fact]
    public void RejectsUnsupportedGeometryInsteadOfFlatteningIt()
    {
        var unsupported = GeoJson.Replace("\"LineString\"", "\"MultiLineString\"", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => Import(unsupported));
    }

    [Fact]
    public void RejectsExpiryBeforePublication()
    {
        Assert.Throws<ArgumentException>(() =>
            new AirportGroundGeoJsonImporter().Import("ZBAD", GeoJson, "v1", "fixture", "test://fixture",
                DateTimeOffset.UnixEpoch.AddDays(2), DateTimeOffset.UnixEpoch.AddDays(1)));
    }

    [Fact]
    public void RejectsEmptyFeatureCollection()
    {
        Assert.Throws<InvalidDataException>(() => Import("""
        { "type": "FeatureCollection", "features": [] }
        """));
    }
}
