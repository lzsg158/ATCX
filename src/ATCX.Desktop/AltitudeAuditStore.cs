using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ATCX.Core.Continuity;

namespace ATCX.Desktop;

/// <summary>
/// Per-Windows-user encrypted storage for historical altitude audit snapshots.
/// Each training run gets its own file; prior runs are never overwritten.
/// The archive contains no active clearance authority and cannot restore a permit.
/// </summary>
public sealed class AltitudeAuditStore
{
    private const int MaximumArchiveBytes = 16_777_216;
    private const int MaximumEncryptedBytes = 16_800_000;
    private static readonly byte[] Entropy = "ATCX.AltitudeAudit.v1"u8.ToArray();
    private readonly string root;

    public AltitudeAuditStore(string? rootDirectory = null)
    {
        var selected = rootDirectory;
        if (string.IsNullOrWhiteSpace(selected))
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local))
                throw new IOException("Local application data directory is unavailable.");
            selected = Path.Combine(local, "ATCX");
        }
        if (!Path.IsPathFullyQualified(selected))
            throw new ArgumentException("Audit directory must be an absolute path.", nameof(rootDirectory));
        root = Path.Combine(selected, "Audit");
    }

    /// <summary>Find the newest archive for this exact flight identity. The caller
    /// must ask the user before importing it; this method only decrypts bytes.</summary>
    public bool TryLoadLatest(FlightIdentity flight, out byte[] archive, out string? error)
    {
        ArgumentNullException.ThrowIfNull(flight);
        archive = [];
        error = null;
        var directory = FlightDirectory(flight);
        if (!Directory.Exists(directory)) return false;

        var files = Directory.EnumerateFiles(directory, "*.audit.dpapi")
            .OrderByDescending(file => Path.GetFileName(file), StringComparer.Ordinal)
            .ToArray();
        if (files.Length == 0) return false;

        try
        {
            var path = files[0];
            if (new FileInfo(path).Length is 0 or > MaximumEncryptedBytes)
            {
                error = "Stored altitude audit has an invalid encrypted size.";
                return false;
            }
            var encrypted = File.ReadAllBytes(path);
            var clear = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            if (clear.Length is 0 or > MaximumArchiveBytes)
            {
                error = "Stored altitude audit has an invalid archive size.";
                return false;
            }
            archive = clear;
            return true;
        }
        catch (CryptographicException)
        {
            error = "Stored altitude audit cannot be decrypted for this Windows user.";
            return false;
        }
        catch (IOException)
        {
            error = "Stored altitude audit cannot be read.";
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            error = "Access to the stored altitude audit was denied.";
            return false;
        }
    }

    /// <summary>Create a new immutable run slot. The returned writer atomically
    /// replaces only this run's file, leaving all earlier flight audits intact.</summary>
    public AltitudeAuditSessionWriter CreateSessionWriter(FlightIdentity flight)
    {
        ArgumentNullException.ThrowIfNull(flight);
        var directory = FlightDirectory(flight);
        Directory.CreateDirectory(directory);
        var name = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfffffff'Z'") + "-" +
            Guid.NewGuid().ToString("N") + ".audit.dpapi";
        var path = Path.Combine(directory, name);
        return new AltitudeAuditSessionWriter(this, path);
    }

    internal bool TrySave(string path, byte[] archive)
    {
        if (archive is null || archive.Length is 0 or > MaximumArchiveBytes) return false;
        string? temporary = null;
        try
        {
            var encrypted = ProtectedData.Protect(archive, Entropy, DataProtectionScope.CurrentUser);
            if (encrypted.Length is 0 or > MaximumEncryptedBytes) return false;
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(encrypted);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            temporary = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            CryptographicException or ArgumentException or NotSupportedException)
        {
            return false;
        }
        finally
        {
            if (temporary is not null && File.Exists(temporary))
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private string FlightDirectory(FlightIdentity flight)
    {
        var identity = JsonSerializer.SerializeToUtf8Bytes(flight);
        var digest = Convert.ToHexString(SHA256.HashData(identity));
        return Path.Combine(root, digest);
    }
}


/// <summary>Atomic writer bound to one immutable training-run file.</summary>
public sealed class AltitudeAuditSessionWriter
{
    private readonly AltitudeAuditStore store;

    internal AltitudeAuditSessionWriter(AltitudeAuditStore store, string encryptedFilePath)
    {
        this.store = store;
        EncryptedFilePath = encryptedFilePath;
    }

    public string EncryptedFilePath { get; }

    public bool Save(byte[] archive) => store.TrySave(EncryptedFilePath, archive);
}
