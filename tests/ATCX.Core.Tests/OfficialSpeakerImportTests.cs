using System.Text;
using Xunit;
using ATCX.Speech.Doubao;

namespace ATCX.Core.Tests;

public class OfficialSpeakerImportTests
{
    [Fact]
    public void ImportsOnlyVersionTwoAndSupportsMultipleLanguages()
    {
        using var json = new MemoryStream(Encoding.UTF8.GetBytes("""
            {"Result":{"Total":2,"Speakers":[
              {"VoiceType":"test-v2","Name":"Test","Gender":"女","ResourceID":"seed-tts-2.0","Languages":[{"Language":"zh-cn"},{"Language":"en-us"}],"TrialURL":"https://example.com/audio"},
              {"VoiceType":"test-v1","Name":"Old","ResourceID":"seed-tts-1.0"}
            ]}}
            """));
        var catalog = new DoubaoVoiceCatalog();
        Assert.Equal(2, catalog.ImportOfficialPage(json));
        Assert.Single(catalog.Search("test-v2", "en-us"));
        Assert.Single(catalog.Search("test-v2", "zh-cn"));
        Assert.Empty(catalog.Search("test-v1"));
    }
}
