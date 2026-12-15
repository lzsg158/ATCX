using System.IO;
using System.Text;

namespace ATCX.Desktop;

internal static class CredentialStoreSmoke
{
    public static void Check()
    {
        var root = Path.Combine(Path.GetTempPath(), "ATCX-Doubao-Credential-Smoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DoubaoCredentialStore(root);
            var expected = new DoubaoCredentialSettings(
                "tts-secret-smoke-value", "asr-secret-smoke-value", "seed-tts-2.0");
            store.Save(expected);
            if (store.Load() != expected) throw new Exception("DPAPI credential round-trip failed.");
            var diagnostic = expected.ToString();
            if (diagnostic.Contains(expected.TtsApiKey, StringComparison.Ordinal) ||
                diagnostic.Contains(expected.AsrApiKey, StringComparison.Ordinal) ||
                !diagnostic.Contains("<redacted>", StringComparison.Ordinal))
                throw new Exception("Credential settings diagnostics exposed a secret.");

            var encrypted = File.ReadAllBytes(store.EncryptedFilePath);
            var storedText = Encoding.UTF8.GetString(encrypted);
            if (storedText.Contains(expected.TtsApiKey, StringComparison.Ordinal) ||
                storedText.Contains(expected.AsrApiKey, StringComparison.Ordinal))
                throw new Exception("Credential file contains plaintext API key.");

            encrypted[^1] ^= 0x5A;
            File.WriteAllBytes(store.EncryptedFilePath, encrypted);
            var tamperRejected = false;
            try { _ = store.Load(); }
            catch (InvalidDataException) { tamperRejected = true; }
            if (!tamperRejected) throw new Exception("Tampered DPAPI credential file was accepted.");

            store.Save(expected);
            store.Clear();
            if (File.Exists(store.EncryptedFilePath)) throw new Exception("DPAPI credential clear failed.");
            Console.WriteLine("PASS: Doubao credentials round-trip through CurrentUser DPAPI, stay encrypted at rest, reject tampering and clear.");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
