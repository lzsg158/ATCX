using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ATCX.Core.Domain;
using ATCX.Speech.Doubao;

namespace ATCX.Speech.Settings;

// No account data, device consent, credentials, simulator identity or clearance state.
public sealed record UserProfile
{
    public required int Version { get; init; }
    public required int Slot { get; init; }
    public required SpeechLanguage PreviewLanguage { get; init; }
    public required double PreviewSpeed { get; init; }
    public required int RetrySeconds { get; init; }
    public required ControllerSeatVoiceSelection[] Seats { get; init; }

    public static UserProfile Default(int slot) => new()
    {
        Version = 1, Slot = slot, PreviewLanguage = SpeechLanguage.ChineseMandarin,
        PreviewSpeed = 1, RetrySeconds = 5, Seats = []
    };
}

public enum ProfileSource { New, Legacy, Saved, Backup, Damaged, Unsupported }
public sealed record ProfileLoad(ProfileSource Source, UserProfile Profile, string Fingerprint)
{
    public bool CanSave => Source is not (ProfileSource.Damaged or ProfileSource.Unsupported);
}

/// <summary>
/// Fixed profile slots in an application-owned, per-user directory. Side-effect-free
/// loading; only an explicit save migrates legacy voices or restores a valid backup.
/// </summary>
public sealed class UserProfileStore
{
    private const int Limit = 32 * 1024;
    private readonly string root;
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, MaxDepth = 6, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public UserProfileStore(string localAppDirectory)
    {
        if (!Path.IsPathFullyQualified(localAppDirectory))
            throw new ArgumentException("User application directory required.", nameof(localAppDirectory));
        root = localAppDirectory;
    }

    private string FileName(int slot) => slot is >= 1 and <= 3
        ? Path.Combine(root, "Profiles", $"settings-{slot}.json")
        : throw new ArgumentOutOfRangeException(nameof(slot));

    private static bool ValidId(string? id)
    {
        if (id == null) return true;
        if (id.Length is < 1 or > 128 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':'))
            return false;
        // Only public voice identifiers, never service credentials.
        if (id.StartsWith("sk-", StringComparison.OrdinalIgnoreCase)) return false;
        return id != Environment.GetEnvironmentVariable(DoubaoTtsOptions.ApiKeyEnvironmentVariable)
            && id != Environment.GetEnvironmentVariable("ATCX_SPEECH_DOUBAO_ASR_API_KEY");
    }

    private static bool Valid(UserProfile p, int slot)
    {
        if (p.Version != 1 || p.Slot != slot || !Enum.IsDefined(p.PreviewLanguage) ||
            p.PreviewSpeed is not (>= 0.5 and <= 2) || p.RetrySeconds is < 5 or > 60 ||
            p.Seats == null || p.Seats.Length > Enum.GetValues<ControllerPosition>().Length) return false;
        var assigned = new HashSet<ControllerPosition>();
        return p.Seats.All(s => s != null && Enum.IsDefined(s.Position) && assigned.Add(s.Position)
            && ValidId(s.ChineseVoiceId) && ValidId(s.EnglishVoiceId));
    }

    private static bool Unique(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => value.EnumerateArray().All(Unique),
        JsonValueKind.Object => value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count()
            == value.EnumerateObject().Count() && value.EnumerateObject().All(p => Unique(p.Value)),
        _ => true
    };

    // An older client's schema and depth limits do not apply to a newer file.
    // Inspect every root version token before deciding a damaged v1 can be
    // replaced from backup. The streaming scan is bounded by the file cap;
    // ordinary deserialization still enforces all v1 restrictions.
    private static bool UnsupportedVersion(ReadOnlySpan<byte> bytes)
    {
        var preamble = System.Text.Encoding.UTF8.Preamble;
        if (bytes.StartsWith(preamble)) bytes = bytes[preamble.Length..];
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = Limit });
        while (reader.Read())
        {
            if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName ||
                !reader.ValueTextEquals("Version"u8)) continue;
            if (reader.Read() && (reader.TokenType != JsonTokenType.Number ||
                !reader.TryGetInt32(out var version) || version != 1)) return true;
        }
        return false;
    }

    // Legacy ControllerVoiceStore wrote an array of selections. Keep that exact
    // shape only for voices.json and use the same domain records in v1.
    private static (ProfileSource, UserProfile?) Parse(byte[] bytes, int slot, bool legacy)
    {
        try
        {
            if (!legacy && UnsupportedVersion(bytes)) return (ProfileSource.Unsupported, null);
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 6 });
            var value = document.RootElement;
            if (!Unique(value)) return (ProfileSource.Damaged, null);
            var seats = legacy ? value : value.GetProperty("Seats");
            if (seats.ValueKind != JsonValueKind.Array || seats.EnumerateArray().Any(s =>
                s.ValueKind != JsonValueKind.Object || !s.TryGetProperty("Position", out var position) ||
                position.ValueKind != JsonValueKind.String || !Enum.GetNames<ControllerPosition>().Contains(position.GetString())))
                return (ProfileSource.Damaged, null);
            var profile = legacy
                ? UserProfile.Default(slot) with { Seats = seats.Deserialize<ControllerSeatVoiceSelection[]>(Options)! }
                : value.Deserialize<UserProfile>(Options);
            if (profile != null && Valid(profile, slot))
                return (legacy ? ProfileSource.Legacy : ProfileSource.Saved, profile);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            // Do not surface a parser exception containing user-provided content.
        }
        return (ProfileSource.Damaged, null);
    }

    private static async Task<(byte[]? Data, bool Oversized)> ReadAsync(string file, CancellationToken ct)
    {
        try
        {
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
            var length = input.Length;
            if (length > Limit) return (null, true);
            var data = new byte[checked((int)length)];
            await input.ReadExactlyAsync(data, ct).ConfigureAwait(false);
            return (data, false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return (null, false); }
    }

    public async Task<ProfileLoad> LoadAsync(int slot, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var path = FileName(slot);
        // Unknown oversized data must not masquerade as an empty recoverable
        // file: a stale backup edit could otherwise overwrite the replacement.
        ProfileLoad Blocked() => new(ProfileSource.Damaged, UserProfile.Default(slot), "oversized");
        var (data, oversized) = await ReadAsync(path, ct).ConfigureAwait(false);
        if (oversized) return Blocked();
        var fingerprint = data == null ? "-" : Convert.ToHexString(SHA256.HashData(data));
        if (data != null)
        {
            var (state, profile) = Parse(data, slot, false);
            if (profile != null || state == ProfileSource.Unsupported)
                return new(state, profile ?? UserProfile.Default(slot), fingerprint);
        }
        var (backup, oversizedBackup) = await ReadAsync(path + ".bak", ct).ConfigureAwait(false);
        if (oversizedBackup) return Blocked();
        if (backup != null)
        {
            var (state, profile) = Parse(backup, slot, false);
            return new(profile == null ? state : ProfileSource.Backup, profile ?? UserProfile.Default(slot),
                fingerprint + ":" + Convert.ToHexString(SHA256.HashData(backup)));
        }
        if (data != null) return new(ProfileSource.Damaged, UserProfile.Default(slot), fingerprint);
        if (slot == 1)
        {
            var (legacy, oversizedLegacy) = await ReadAsync(Path.Combine(root, "voices.json"), ct).ConfigureAwait(false);
            if (oversizedLegacy) return Blocked();
            if (legacy is null) return new(ProfileSource.New, UserProfile.Default(slot), fingerprint);
            var (state, profile) = Parse(legacy, slot, true);
            return new(state, profile ?? UserProfile.Default(slot),
                "legacy:" + Convert.ToHexString(SHA256.HashData(legacy)));
        }
        return new(ProfileSource.New, UserProfile.Default(slot), fingerprint);
    }

    public async Task<ProfileLoad> SaveAsync(ProfileLoad loaded, UserProfile profile, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var slot = loaded.Profile.Slot;
        var path = FileName(slot);
        if (!loaded.CanSave || profile.Seats == null) throw new InvalidDataException("Invalid profile.");
        var snapshot = profile with { Seats = profile.Seats.ToArray() };
        if (!Valid(snapshot, slot)) throw new InvalidDataException("Invalid profile.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, Options);
        if (bytes.Length > Limit) throw new InvalidDataException("Profile exceeds size limit.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Serialize cooperating writers and reject an edit based on an older snapshot.
        await using var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None);
        var current = await LoadAsync(slot, ct).ConfigureAwait(false);
        if (!current.CanSave || loaded.Fingerprint != current.Fingerprint || current.Source != loaded.Source)
            throw new InvalidOperationException("Reload profile before saving.");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await output.WriteAsync(bytes, ct).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            if (current.Source == ProfileSource.Saved)
                File.Replace(temporary, path, path + ".bak");
            else
                File.Move(temporary, path, overwrite: current.Source == ProfileSource.Backup);
        }
        finally { File.Delete(temporary); }
        return new(ProfileSource.Saved, snapshot, Convert.ToHexString(SHA256.HashData(bytes)));
    }
}
