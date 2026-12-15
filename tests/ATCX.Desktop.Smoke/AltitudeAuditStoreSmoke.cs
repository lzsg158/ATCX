using System.IO;
using System.Threading;
using System.Text;
using ATCX.Core.Continuity;

namespace ATCX.Desktop;

internal static class AltitudeAuditStoreSmoke
{
    public static void Check()
    {
        var root = Path.Combine(Path.GetTempPath(), "ATCX-Altitude-Audit-Smoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AltitudeAuditStore(root);
            var flight = new FlightIdentity("ZBAD", "ZSJN", "CCA1234", "A320");
            var first = store.CreateSessionWriter(flight);
            var firstArchive = Encoding.UTF8.GetBytes("ATCX-HISTORICAL-AUDIT-FIRST-RUN");
            if (!first.Save(firstArchive)) throw new Exception("Could not persist the first altitude audit.");

            var encrypted = File.ReadAllBytes(first.EncryptedFilePath);
            if (Encoding.UTF8.GetString(encrypted).Contains("ATCX-HISTORICAL-AUDIT-FIRST-RUN", StringComparison.Ordinal))
                throw new Exception("Altitude audit file contains plaintext.");
            if (!store.TryLoadLatest(flight, out var loaded, out var loadError) ||
                !loaded.SequenceEqual(firstArchive))
                throw new Exception("Altitude audit DPAPI round-trip failed: " + loadError);

            encrypted[^1] ^= 0x5A;
            File.WriteAllBytes(first.EncryptedFilePath, encrypted);
            if (store.TryLoadLatest(flight, out _, out var tamperError) || string.IsNullOrWhiteSpace(tamperError))
                throw new Exception("Tampered altitude audit was accepted.");

            Thread.Sleep(5); // Ensure the next run has a later sortable UTC filename.
            var second = store.CreateSessionWriter(flight);
            var secondArchive = Encoding.UTF8.GetBytes("ATCX-HISTORICAL-AUDIT-SECOND-RUN");
            if (!second.Save(secondArchive)) throw new Exception("Could not persist the second altitude audit.");
            if (!File.Exists(first.EncryptedFilePath))
                throw new Exception("Starting a new flight deleted the previous run's audit.");
            if (!store.TryLoadLatest(flight, out loaded, out loadError) ||
                !loaded.SequenceEqual(secondArchive))
                throw new Exception("Latest per-run altitude audit was not selected: " + loadError);

            Console.WriteLine("PASS: altitude audit uses CurrentUser DPAPI, atomic per-run files, tamper rejection and prior-run preservation.");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
