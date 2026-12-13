using System.Text.Json;

namespace ATCX.Speech.Doubao;

public sealed record DoubaoVoice(string Id, string Name, string Language, string Gender, string[]? Languages = null, string? TrialUrl = null);

public sealed class DoubaoVoiceCatalog
{
    private readonly Dictionary<string, DoubaoVoice> _voices = new(StringComparer.Ordinal);
    public DoubaoVoiceCatalog()
    {
        Add(new("zh_female_tianmeitaozi_uranus_bigtts", "甜美桃子", "中文", "女"));
        Add(new("zh_male_dayi_uranus_bigtts", "大益", "中文", "男"));
        Add(new("zh_female_vv_uranus_bigtts", "Vivi 2.0", "中文", "女"));
    }

    public int ImportOfficialPage(Stream json)
    {
        var page = OfficialSpeakerImport.ParsePage(json);
        foreach (var speaker in page.Speakers)
            Add(new(speaker.Id, speaker.Name, string.Join(", ", speaker.Languages), speaker.Gender, speaker.Languages, speaker.TrialUrl));
        return page.Total;
    }

    public void Add(DoubaoVoice voice)
    {
        ArgumentNullException.ThrowIfNull(voice);
        if (string.IsNullOrWhiteSpace(voice.Id) || string.IsNullOrWhiteSpace(voice.Name))
            throw new ArgumentException("Voice ID and name are required.");
        _voices[voice.Id] = voice;
    }

    public async Task ImportAsync(Stream json, CancellationToken cancellationToken = default)
    {
        var entries = await JsonSerializer.DeserializeAsync<DoubaoVoice[]>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }, cancellationToken)
            ?? throw new InvalidDataException("Expected a voice array.");
        foreach (var entry in entries)
            if (entry is null || string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.Name))
                throw new InvalidDataException("Invalid voice entry.");
        foreach (var entry in entries) Add(entry);
    }

    public IReadOnlyList<DoubaoVoice> Search(string? query = null, string? language = null, string? gender = null)
        => _voices.Values.Where(v =>
            (string.IsNullOrWhiteSpace(query) || v.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || v.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrWhiteSpace(language) || string.Equals(v.Language, language, StringComparison.OrdinalIgnoreCase) || (v.Languages?.Contains(language, StringComparer.OrdinalIgnoreCase) ?? false))
            && (string.IsNullOrWhiteSpace(gender) || string.Equals(v.Gender, gender, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(v => v.Name, StringComparer.Ordinal).ThenBy(v => v.Id, StringComparer.Ordinal).ToArray();
}
