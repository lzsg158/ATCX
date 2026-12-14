using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ATCX.Core.Airports;
using Xunit;

namespace ATCX.Core.Tests;

// All artifacts, identifiers and review decisions below are synthetic test-only values.
public sealed class AviationDataCatalogTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 3, 0, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Bytes = "test-only, not an airport dataset"u8.ToArray();
    private static readonly AviationManifest Demo = new(1, "CN", "TEST", AviationLayer.Ground, "fixture-01",
        "2608", "Fixture", "https://example.invalid/edition", "SIM-TEST", Now.AddDays(-4),
        Now.AddDays(-1), Now.AddDays(3), Convert.ToHexString(SHA256.HashData(Bytes)));

    private sealed class FixtureReviewer : IAviationReviewSource
    {
        public Func<AviationManifest, AviationReview?> Review = Approve;
        public AviationReview? Resolve(AviationManifest manifest, DateTimeOffset now) => Review(manifest);
    }

    private static AviationReview Approve(AviationManifest m) =>
        new(m, "review-1", Now.AddHours(-1), Now.AddDays(10), true, true, true, true);

    private static AviationDataStatus Stage(AviationDataCatalog c, AviationManifest m) =>
        c.Stage(JsonSerializer.SerializeToUtf8Bytes(m), Bytes);

    private static void Enable(AviationDataCatalog c, AviationManifest m)
    {
        Assert.Equal(AviationDataStatus.Staged, Stage(c, m));
        Assert.Equal(AviationDataStatus.Ready, c.Activate(m, c.Revision, Now));
    }

    [Theory]
    [InlineData("CN")]
    [InlineData("HK")]
    [InlineData("MO")]
    [InlineData("TW")]
    public void ScopeAndLayerAreNeverInferredFromANameOrPresenceInInventory(string region)
    {
        var catalog = new AviationDataCatalog(new FixtureReviewer());
        var m = Demo with { Region = region };
        Assert.Equal(AviationDataStatus.Missing, catalog.Inspect(region, "TEST", m.Layers, Now).Status);
        Assert.Equal(AviationDataStatus.Staged, Stage(catalog, m));
        Assert.Single(catalog.Inventory());
        Assert.Null(catalog.Inspect(region, "TEST", m.Layers, Now).Active);
        Assert.Equal(AviationDataStatus.Ready, catalog.Activate(m, catalog.Revision, Now));
        Assert.True(catalog.IsGroundCurrent(region, "TEST", m.Version, m.Airac, m.Sha256, Now));
        Assert.False(catalog.IsGroundCurrent(region, "TEST", "other", m.Airac, m.Sha256, Now));
        Assert.False(catalog.IsGroundCurrent(region, "TEST", m.Version, "2607", m.Sha256, Now));
        Assert.False(catalog.IsGroundCurrent(region, "TEST", m.Version, m.Airac, new string('0', 64), Now));
        Assert.False(catalog.IsGroundCurrent(region == "HK" ? "MO" : "HK", "TEST", m.Version, m.Airac, m.Sha256, Now));
        Assert.False(catalog.Inspect(region, "TEST", AviationLayer.Sid, Now).UsableForSimulation);
        Assert.Null(catalog.Inspect(region, "FAKE", m.Layers, Now).Active);
    }

    [Fact]
    public void NoHostedReviewNeverEnablesImportedData()
    {
        var c = new AviationDataCatalog();
        Assert.Equal(AviationDataStatus.Staged, Stage(c, Demo));
        Assert.Equal(AviationDataStatus.Unreviewed, c.Activate(Demo, c.Revision, Now));
        Assert.False(c.Inspect(Demo.Region, Demo.Airport, Demo.Layers, Now).UsableForSimulation);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("license")]
    [InlineData("scope")]
    [InlineData("calendar")]
    [InlineData("mismatch")]
    [InlineData("future")]
    [InlineData("expired")]
    [InlineData("missing")]
    [InlineData("changed")]
    [InlineData("fault")]
    public void LiveIndependentReviewMustRemainBoundAndAvailable(string problem)
    {
        var provider = new FixtureReviewer();
        var c = new AviationDataCatalog(provider);
        Enable(c, Demo);
        provider.Review = m => problem switch
        {
            "source" => Approve(m) with { ProvenanceVerified = false },
            "license" => Approve(m) with { SimulationLicensed = false },
            "scope" => Approve(m) with { LayersVerified = false },
            "calendar" => Approve(m) with { CalendarVerified = false },
            "mismatch" => Approve(m with { LicenseReference = "different" }),
            "future" => Approve(m) with { Reviewed = Now.AddMinutes(1) },
            "expired" => Approve(m) with { ValidUntil = Now },
            "changed" => Approve(m) with { DecisionId = "new-review" },
            "fault" => throw new InvalidOperationException(),
            _ => null
        };
        var result = c.Inspect(Demo.Region, Demo.Airport, Demo.Layers, Now);
        Assert.Equal(AviationDataStatus.Unreviewed, result.Status);
        Assert.Null(result.Active);
    }

    [Fact]
    public void FutureExpiryAndRollbackClockAreFailClosed()
    {
        var c = new AviationDataCatalog(new FixtureReviewer());
        Stage(c, Demo);
        Assert.Equal(AviationDataStatus.Future, c.Activate(Demo, c.Revision, Demo.Effective.AddTicks(-1)));
        Assert.Equal(AviationDataStatus.Ready, c.Activate(Demo, c.Revision, Now));
        Assert.True(c.Inspect("CN", "TEST", Demo.Layers, Demo.Expires.AddTicks(-1)).UsableForSimulation);
        Assert.Equal(AviationDataStatus.Expired, c.Inspect("CN", "TEST", Demo.Layers, Demo.Expires).Status);
        Assert.Equal(AviationDataStatus.TimeReversal, c.Activate(Demo, c.Revision, Now));
        Assert.Equal(AviationDataStatus.TimeReversal, c.Inspect("CN", "TEST", Demo.Layers, Now).Status);
    }

    [Fact]
    public void RejectsWrongDigestUnknownSchemaDuplicateFieldsAndMalformedDates()
    {
        var c = new AviationDataCatalog(new FixtureReviewer());
        var manifest = JsonSerializer.Serialize(Demo);
        foreach (var changed in new[]
        {
            Demo with { Region = "XX" }, Demo with { Airport = "REGION" }, Demo with { Schema = 2 },
            Demo with { Layers = AviationLayer.None }, Demo with { Layers = (AviationLayer)4096 },
            Demo with { Version = "" }, Demo with { Expires = Demo.Effective },
            Demo with { Publisher = "" }, Demo with { Source = "http://example.invalid" },
            Demo with { Source = "https://name@example.invalid/file" }, Demo with { LicenseReference = "" },
            Demo with { Airac = "2400" }, Demo with { Airac = "abcd" }, Demo with { Airac = "2415" }
        }) Assert.Equal(AviationDataStatus.Invalid, Stage(c, changed));
        Assert.Equal(AviationDataStatus.Invalid, c.Stage(Encoding.UTF8.GetBytes(manifest), "changed"u8));
        foreach (var json in new[] { "{", "null", "[]", manifest.Replace("+00:00", ""),
                     "{\"Schema\":1," + manifest[1..], "{\"VerifiedOfficial\":true," + manifest[1..] })
            Assert.Equal(AviationDataStatus.Invalid, c.Stage(Encoding.UTF8.GetBytes(json), Bytes));
        Assert.Empty(c.Inventory());
    }

    [Fact]
    public void SameVersionChangedPayloadOrRightsQuarantinesRatherThanReplacing()
    {
        var c = new AviationDataCatalog(new FixtureReviewer());
        Enable(c, Demo);
        var rev = c.Revision;
        Assert.Equal(AviationDataStatus.Staged, Stage(c, Demo));
        Assert.Equal(rev, c.Revision);
        Assert.Equal(AviationDataStatus.Conflict, Stage(c, Demo with { LicenseReference = "different" }));
        Assert.Equal(AviationDataStatus.Conflict, c.Inspect("CN", "TEST", Demo.Layers, Now).Status);
        Assert.Equal(AviationDataStatus.Conflict, c.Activate(Demo, c.Revision, Now));
        Assert.Equal(AviationDataStatus.Conflict, Stage(c, Demo));
        var next = Demo with { Version = "fixture-02" };
        Enable(c, next);
        var alternate = "new fake fixture"u8;
        var conflict = next with { Sha256 = Convert.ToHexString(SHA256.HashData(alternate)) };
        Assert.Equal(AviationDataStatus.Conflict, c.Stage(JsonSerializer.SerializeToUtf8Bytes(conflict), alternate));
        Assert.Null(c.Inspect("CN", "TEST", Demo.Layers, Now).Active);
    }

    [Fact]
    public void PartialReplacementNeverSplicesTheOldTopologyAndRollbackIsExplicit()
    {
        var c = new AviationDataCatalog(new FixtureReviewer());
        Enable(c, Demo);
        var rev = c.Revision;
        var update = Demo with { Version = "fixture-02", Layers = AviationLayer.Runway };
        Stage(c, update);
        Assert.Equal(AviationDataStatus.RevisionMismatch, c.Activate(update, rev, Now));
        Assert.Equal(AviationDataStatus.Ready, c.Activate(update, c.Revision, Now));
        Assert.Null(c.Inspect("CN", "TEST", AviationLayer.Topology, Now).Active);
        Assert.Null(c.Inspect("CN", "TEST", AviationLayer.Ground, Now).Active);
        Assert.True(c.Withdraw(update));
        Assert.Equal(AviationDataStatus.Withdrawn, c.Inspect("CN", "TEST", AviationLayer.Runway, Now).Status);
        Assert.Equal(AviationDataStatus.Withdrawn, c.Activate(update, c.Revision, Now));
        Assert.Equal(AviationDataStatus.Ready, c.Activate(Demo, c.Revision, Now));
        Assert.Equal(Demo, c.Inspect("CN", "TEST", AviationLayer.Ground, Now).Active);
    }

    [Fact]
    public void NoCombiningDisjointManifestsEvenUnderMatchingCycle()
    {
        var c = new AviationDataCatalog(new FixtureReviewer());
        Enable(c, Demo with { Layers = AviationLayer.Sid | AviationLayer.Star | AviationLayer.Approach });
        Enable(c, Demo with { Version = "other", Layers = AviationLayer.Airway | AviationLayer.Sector });
        Assert.Equal(AviationDataStatus.Conflict, c.Inspect("CN", "TEST", AviationLayer.Navigation, Now).Status);
        Enable(c, Demo with { Airport = "REGION", Layers = AviationLayer.Sector | AviationLayer.Airway });
        Assert.True(c.Inspect("CN", "REGION", AviationLayer.Sector, Now).UsableForSimulation);
        Assert.Equal(AviationDataStatus.Invalid, c.Inspect("CN", "REGION", AviationLayer.Stand, Now).Status);
    }
}
