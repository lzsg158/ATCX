using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ATCX.Core.Airports;

[Flags]
public enum AviationLayer
{
    None = 0, Runway = 1, Taxiway = 2, Stand = 4, HoldShort = 8, Restricted = 16,
    Topology = 32, Airway = 64, Sid = 128, Star = 256, Approach = 512, Sector = 1024,
    Airport = 2048,
    Ground = Runway | Taxiway | Stand | HoldShort | Restricted | Topology,
    Navigation = Airway | Sid | Star | Approach | Sector,
    All = Airport | Ground | Navigation
}

// An immutable description of ONE scoped artifact, not a source of authority.
// Airport is an explicit ICAO location, or REGION for regional airway/sector inventory.
public sealed record AviationManifest(int Schema, string Region, string Airport, AviationLayer Layers,
    string Version, string Airac, string Publisher, string Source, string LicenseReference,
    DateTimeOffset Published, DateTimeOffset Effective, DateTimeOffset Expires, string Sha256);

/// <summary>
/// Nonblocking, independent host attestation. Verify the exact manifest and content digest,
/// applicable source rights, the edition's actual AIRAC window and all declared layers.
/// No default approver. Neither imported JSON nor a checksum is an approval.
/// </summary>
public interface IAviationReviewSource
{
    AviationReview? Resolve(AviationManifest manifest, DateTimeOffset now);
}

public sealed record AviationReview(AviationManifest Manifest, string DecisionId, DateTimeOffset Reviewed,
    DateTimeOffset ValidUntil, bool ProvenanceVerified, bool SimulationLicensed, bool LayersVerified,
    bool CalendarVerified);

public enum AviationDataStatus
{
    Missing, Invalid, Unreviewed, Future, Expired, Conflict, Withdrawn, TimeReversal,
    RevisionMismatch, Staged, Ready, CapacityExceeded
}

public sealed record AviationCoverage(string Region, string Airport, AviationLayer Layer,
    AviationDataStatus Status, AviationManifest? Active)
{
    // This flag is never a clearance, a current NOTAM check or permission to redistribute.
    public bool UsableForSimulation => Status == AviationDataStatus.Ready;
}

/// <summary>
/// Session-local metadata catalog. Payloads are hashed, never retained or executed.
/// Stage -> independent host review -> atomic activation. Re-check at point of use.
/// No implicit activation, selection of latest version, or fallback to older data.
/// </summary>
public sealed class AviationDataCatalog(IAviationReviewSource? reviews = null)
{
    private const int MaxEntries = 4096;
    private readonly object gate = new();
    private readonly Dictionary<(string Region, string Airport, string Version), AviationManifest> inventory = new();
    private readonly HashSet<(string, string, string)> conflicts = new(), withdrawn = new();
    private readonly Dictionary<(string, string, AviationLayer), (AviationManifest Data, string Review)> current = new();
    private DateTimeOffset watermark;
    private long revision;
    private bool reviewing;
    public long Revision { get { lock (gate) return revision; } }

    private static readonly JsonSerializerOptions Options = new()
    {
        MaxDepth = 3, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static bool FieldsPresent(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in json.EnumerateObject())
        {
            if (!seen.Add(entry.Name)) return false;
            if (entry.Name is "Published" or "Effective" or "Expires")
            {
                if (entry.Value.ValueKind != JsonValueKind.String || entry.Value.GetString() is not { } time ||
                    !(time.EndsWith('Z') || time.EndsWith("+00:00", StringComparison.Ordinal))) return false;
            }
        }
        return seen.Count == 13;
    }

    public AviationDataStatus Stage(ReadOnlyMemory<byte> manifestJson, ReadOnlySpan<byte> payload)
    {
        if (manifestJson.Length is 0 or > 16384 || payload.Length is 0 or > 67108864)
            return AviationDataStatus.Invalid;
        AviationManifest? m;
        try
        {
            // Only flat, exact-schema manifests; reject duplicates before deserialization.
            using var json = JsonDocument.Parse(manifestJson.ToArray(), new JsonDocumentOptions { MaxDepth = 3 });
            if (!FieldsPresent(json.RootElement)) return AviationDataStatus.Invalid;
            m = json.RootElement.Deserialize<AviationManifest>(Options);
        }
        catch (JsonException) { return AviationDataStatus.Invalid; }
        if (m == null || !WellFormed(m) || Convert.ToHexString(SHA256.HashData(payload)) != m.Sha256)
            return AviationDataStatus.Invalid;
        lock (gate)
        {
            if (reviewing) return AviationDataStatus.Unreviewed;
            var key = Key(m);
            if (conflicts.Contains(key)) return AviationDataStatus.Conflict;
            if (withdrawn.Contains(key)) return AviationDataStatus.Withdrawn;
            if (inventory.TryGetValue(key, out var prior))
            {
                if (prior == m) return AviationDataStatus.Staged;
                // A source, license, layer, range or payload change under the same edition
                // invalidates that edition. Recovery requires a distinct version and review.
                conflicts.Add(key);
                revision++;
                return AviationDataStatus.Conflict;
            }
            if (inventory.Count >= MaxEntries) return AviationDataStatus.CapacityExceeded;
            inventory.Add(key, m);
            revision++;
            return AviationDataStatus.Staged;
        }
    }

    public IReadOnlyList<AviationManifest> Inventory()
    {
        lock (gate) return inventory.Values.OrderBy(m => m.Region, StringComparer.Ordinal)
            .ThenBy(m => m.Airport, StringComparer.Ordinal).ThenBy(m => m.Version, StringComparer.Ordinal).ToArray();
    }

    public bool Withdraw(AviationManifest m)
    {
        lock (gate)
        {
            if (reviewing || !Matches(m) || !withdrawn.Add(Key(m))) return false;
            revision++;
            return true;
        }
    }

    // Supply the revision captured by the reviewer. This is also the explicit rollback path:
    // the previous version must be reviewed again and still be within both validity periods.
    public AviationDataStatus Activate(AviationManifest m, long expectedRevision, DateTimeOffset now)
    {
        lock (gate)
        {
            if (reviewing || !Matches(m)) return AviationDataStatus.Missing;
            if (expectedRevision != revision) return AviationDataStatus.RevisionMismatch;
            if (!Advance(now)) return AviationDataStatus.TimeReversal;
            var state = Check(m, null, now, out var decision);
            if (state != AviationDataStatus.Ready) return state;
            // Withdraw the complete superseded bundle, not just overlapping layers.
            // A partial update must never leave an old topology beside a new runway map.
            var superseded = current.Where(p => p.Key.Item1 == m.Region && p.Key.Item2 == m.Airport &&
                (p.Key.Item3 & m.Layers) != 0).Select(p => p.Value.Data).ToHashSet();
            foreach (var old in superseded)
                foreach (var layer in Individual(old.Layers)) current.Remove((old.Region, old.Airport, layer));
            foreach (var layer in Individual(m.Layers)) current[(m.Region, m.Airport, layer)] = (m, decision!);
            revision++;
            return state;
        }
    }

    public AviationCoverage Inspect(string region, string airport, AviationLayer layers, DateTimeOffset now)
    {
        AviationCoverage Fail(AviationDataStatus status) => new(region, airport, layers, status, null);
        lock (gate)
        {
            if (reviewing) return Fail(AviationDataStatus.Unreviewed);
            if (!ValidScope(region, airport, layers)) return Fail(AviationDataStatus.Invalid);
            if (!Advance(now)) return Fail(AviationDataStatus.TimeReversal);
            (AviationManifest Data, string Review)? found = null;
            foreach (var layer in Individual(layers))
            {
                if (!current.TryGetValue((region, airport, layer), out var hit)) return Fail(AviationDataStatus.Missing);
                if (found.HasValue && found.Value != hit) return Fail(AviationDataStatus.Conflict);
                found = hit;
            }
            if (found is not { } selected) return Fail(AviationDataStatus.Missing);
            var result = Check(selected.Data, selected.Review, now, out _);
            return result == AviationDataStatus.Ready
                ? new(region, airport, layers, result, selected.Data)
                : Fail(result);
        }
    }

    public bool IsGroundCurrent(string region, string airport, string version, string airac, string sha256,
        DateTimeOffset now) => Inspect(region, airport, AviationLayer.Ground, now).Active is { } m &&
            m.Version == version && m.Airac == airac && m.Sha256 == sha256;

    private AviationDataStatus Check(AviationManifest m, string? expected, DateTimeOffset now, out string? decision)
    {
        decision = null;
        if (conflicts.Contains(Key(m))) return AviationDataStatus.Conflict;
        if (withdrawn.Contains(Key(m))) return AviationDataStatus.Withdrawn;
        if (now < m.Effective) return AviationDataStatus.Future;
        if (now >= m.Expires) return AviationDataStatus.Expired;
        AviationReview? proof;
        reviewing = true;
        try { proof = reviews?.Resolve(m, now); }
        catch (Exception) { return AviationDataStatus.Unreviewed; }
        finally { reviewing = false; }
        if (proof == null || proof.Manifest != m || !Token(proof.DecisionId) ||
            (expected != null && expected != proof.DecisionId) || !proof.ProvenanceVerified ||
            !proof.SimulationLicensed || !proof.LayersVerified || !proof.CalendarVerified ||
            proof.Reviewed < m.Published || proof.Reviewed > now || proof.ValidUntil <= now)
            return AviationDataStatus.Unreviewed;
        decision = proof.DecisionId;
        return AviationDataStatus.Ready;
    }

    private bool Advance(DateTimeOffset now)
    {
        if (now < watermark) return false;
        watermark = now;
        return true;
    }

    private bool Matches(AviationManifest m) => m != null && inventory.TryGetValue(Key(m), out var prior) && prior == m;
    private static (string, string, string) Key(AviationManifest m) => (m.Region, m.Airport, m.Version);

    private static IEnumerable<AviationLayer> Individual(AviationLayer layers)
    {
        for (var bit = 1; bit <= (int)AviationLayer.Airport; bit <<= 1)
            if (((int)layers & bit) != 0) yield return (AviationLayer)bit;
    }

    private static bool Token(string value) => value is { Length: > 0 and <= 96 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    private static bool Text(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 256 &&
        value == value.Trim() && !value.Any(char.IsControl);

    private static bool ValidScope(string region, string airport, AviationLayer layers) =>
        region is "CN" or "HK" or "MO" or "TW" && layers != AviationLayer.None && (layers & ~AviationLayer.All) == 0 &&
        ((airport == "REGION" && (layers & ~(AviationLayer.Airway | AviationLayer.Sector)) == 0) ||
         (airport is { Length: 4 } && airport.All(char.IsAsciiLetterUpper)));

    private static bool WellFormed(AviationManifest item) => item.Schema == 1 &&
        ValidScope(item.Region, item.Airport, item.Layers) && Token(item.Version) &&
        item.Airac is { Length: 4 } && item.Airac.All(char.IsAsciiDigit) &&
        int.Parse(item.Airac.AsSpan(2), System.Globalization.CultureInfo.InvariantCulture) is >= 1 and <= 13 &&
        Text(item.Publisher) && Text(item.LicenseReference) && Text(item.Source) &&
        Uri.TryCreate(item.Source, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        item.Published != default && item.Published <= item.Effective && item.Effective < item.Expires &&
        item.Published.Offset == TimeSpan.Zero && item.Effective.Offset == TimeSpan.Zero &&
        item.Expires.Offset == TimeSpan.Zero && item.Sha256 is { Length: 64 } &&
        item.Sha256.All(char.IsAsciiHexDigitUpper);
}
