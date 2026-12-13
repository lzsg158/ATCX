using System.Text.Json;

namespace ATCX.Speech.Doubao;

public sealed record OfficialSpeaker(string Id, string Name, string Gender,
    string[] Languages, string? TrialUrl);

public static class OfficialSpeakerImport
{
    public static (int Total, IReadOnlyList<OfficialSpeaker> Speakers) ParsePage(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = doc.RootElement.GetProperty("Result");
        var total = result.GetProperty("Total").GetInt32();
        var speakers = new List<OfficialSpeaker>();
        foreach (var item in result.GetProperty("Speakers").EnumerateArray())
        {
            if (Read(item, "ResourceID") != "seed-tts-2.0") continue;
            var id = Read(item, "VoiceType");
            var name = Read(item, "Name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                throw new InvalidDataException("Missing speaker ID or name.");
            var languages = item.TryGetProperty("Languages", out var langs)
                ? langs.EnumerateArray().Select(x => Read(x, "Language"))
                    .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : Array.Empty<string>();
            speakers.Add(new(id, name, Read(item, "Gender") ?? "", languages, Read(item, "TrialURL")));
        }
        return (total, speakers);
    }

    private static string? Read(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}
