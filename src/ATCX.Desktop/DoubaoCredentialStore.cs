using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace ATCX.Desktop;

public sealed record DoubaoCredentialSettings(
    string TtsApiKey = "",
    string AsrApiKey = "",
    string TtsResourceId = "")
{
    // Records include all positional properties in their generated ToString().
    // Never allow a diagnostic interpolation to reveal credentials.
    public override string ToString() =>
        $"DoubaoCredentialSettings {{ TtsApiKey = {(string.IsNullOrEmpty(TtsApiKey) ? "<empty>" : "<redacted>")}, " +
        $"AsrApiKey = {(string.IsNullOrEmpty(AsrApiKey) ? "<empty>" : "<redacted>")}, " +
        $"TtsResourceId = {TtsResourceId} }}";
}

/// <summary>Per-Windows-user DPAPI storage for Doubao API credentials.</summary>
public sealed class DoubaoCredentialStore
{
    private const int MaximumEncryptedBytes = 16 * 1024;
    private const int MaximumApiKeyLength = 4096;
    private static readonly byte[] Entropy = "ATCX.Doubao.Credentials.v1"u8.ToArray();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        MaxDepth = 3,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    private readonly string path;
    public string EncryptedFilePath => path;

    public DoubaoCredentialStore(string? rootDirectory = null)
    {
        var root = rootDirectory;
        if (string.IsNullOrWhiteSpace(root))
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local))
                throw new IOException("Local application data directory is unavailable.");
            root = Path.Combine(local, "ATCX");
        }
        if (!Path.IsPathFullyQualified(root))
            throw new ArgumentException("Credential directory must be an absolute path.", nameof(rootDirectory));
        path = Path.Combine(root, "Secrets", "doubao.credentials.dpapi");
    }

    public DoubaoCredentialSettings Load()
    {
        if (!File.Exists(path)) return new DoubaoCredentialSettings();
        if (new FileInfo(path).Length is 0 or > MaximumEncryptedBytes)
            throw new InvalidDataException("Stored Doubao credentials have an invalid size.");

        var encrypted = File.ReadAllBytes(path);
        try
        {
            var clear = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            var settings = JsonSerializer.Deserialize<DoubaoCredentialSettings>(clear, JsonOptions);
            if (settings is null || !Valid(settings))
                throw new InvalidDataException("Stored Doubao credentials are invalid.");
            return settings;
        }
        catch (CryptographicException)
        {
            throw new InvalidDataException("Stored Doubao credentials could not be decrypted for this Windows user.");
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Stored Doubao credentials contain invalid data.");
        }
    }

    public void Save(DoubaoCredentialSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = settings with
        {
            TtsApiKey = settings.TtsApiKey?.Trim() ?? string.Empty,
            AsrApiKey = settings.AsrApiKey?.Trim() ?? string.Empty,
            TtsResourceId = settings.TtsResourceId?.Trim() ?? string.Empty
        };
        if (!Valid(normalized))
            throw new InvalidDataException("Doubao credential settings are invalid.");

        var clear = JsonSerializer.SerializeToUtf8Bytes(normalized, JsonOptions);
        var encrypted = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser);
        if (encrypted.Length > MaximumEncryptedBytes)
            throw new InvalidDataException("Encrypted Doubao credentials exceed the size limit.");

        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(encrypted);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public void Clear()
    {
        if (File.Exists(path)) File.Delete(path);
    }

    private static bool Valid(DoubaoCredentialSettings settings) =>
        settings.TtsApiKey is { Length: <= MaximumApiKeyLength } &&
        settings.AsrApiKey is { Length: <= MaximumApiKeyLength } &&
        !settings.TtsApiKey.Any(char.IsControl) &&
        !settings.AsrApiKey.Any(char.IsControl) &&
        settings.TtsResourceId is { Length: <= 128 } &&
        (settings.TtsResourceId.Length == 0 ||
         settings.TtsResourceId.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or ':'));
}
