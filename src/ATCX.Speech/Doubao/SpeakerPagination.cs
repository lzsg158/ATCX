namespace ATCX.Speech.Doubao;

public static class SpeakerPagination
{
    // Transport supplies authenticated ListSpeakers responses for Page and Limit.
    public static async Task<IReadOnlyList<OfficialSpeaker>> FetchAllAsync(
        Func<int, int, CancellationToken, Task<Stream>> fetchPage,
        CancellationToken cancellationToken = default)
    {
        const int limit = 30;
        var voices = new Dictionary<string, OfficialSpeaker>(StringComparer.Ordinal);
        for (int page = 1; page <= 1000; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var stream = await fetchPage(page, limit, cancellationToken);
            var result = OfficialSpeakerImport.ParsePage(stream);
            if (result.Total < 0) throw new InvalidDataException("Invalid speaker total.");
            foreach (var voice in result.Speakers) voices[voice.Id] = voice;
            if ((long)page * limit >= result.Total) return voices.Values.ToArray();
            if (result.Speakers.Count == 0)
                throw new InvalidDataException("Unexpected empty speaker page.");
        }
        throw new InvalidDataException("Speaker pagination limit exceeded.");
    }
}
