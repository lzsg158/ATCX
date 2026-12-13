using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ATCX.Speech.Doubao;

public sealed class OfficialSpeakerClient(HttpClient http, string accessKey, string secretKey)
{
    private const string Host = "open.volcengineapi.com";
    private const string Query = "Action=ListSpeakers&Version=2025-05-20";
    private const string SignedHeaders = "host;x-content-sha256;x-date";

    public Task<IReadOnlyList<OfficialSpeaker>> FetchAllAsync(CancellationToken ct = default)
        => SpeakerPagination.FetchAllAsync(FetchPageAsync, ct);

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
    private static byte[] Sign(byte[] key, string text) =>
        HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));
    private static string Hash(string text) => Hex(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private async Task<Stream> FetchPageAsync(int page, int limit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(accessKey) || string.IsNullOrWhiteSpace(secretKey))
            throw new InvalidOperationException("ListSpeakers requires separate AK/SK credentials.");
        var body = JsonSerializer.Serialize(new { ResourceIDs = new[] { "seed-tts-2.0" }, Page = page, Limit = limit });
        var date = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var day = date[..8];
        var hash = Hash(body);
        var scope = day + "/cn-beijing/speech_saas_prod/request";
        var canonical = $"POST\n/\n{Query}\nhost:{Host}\nx-content-sha256:{hash}\nx-date:{date}\n\n{SignedHeaders}\n{hash}";
        var key = Sign(Sign(Sign(Sign(Encoding.UTF8.GetBytes(secretKey), day), "cn-beijing"), "speech_saas_prod"), "request");
        var signature = Hex(Sign(key, $"HMAC-SHA256\n{date}\n{scope}\n{Hash(canonical)}"));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{Host}/?{Query}");
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Host = Host;
        request.Headers.Add("X-Date", date);
        request.Headers.Add("X-Content-Sha256", hash);
        request.Headers.TryAddWithoutValidation("Authorization", $"HMAC-SHA256 Credential={accessKey}/{scope}, SignedHeaders={SignedHeaders}, Signature={signature}");
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return new MemoryStream(await response.Content.ReadAsByteArrayAsync(ct), writable: false);
    }
}
