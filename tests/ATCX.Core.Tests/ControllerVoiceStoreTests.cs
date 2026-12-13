using Xunit;
using ATCX.Core.Domain;
using ATCX.Speech;
using ATCX.Speech.Doubao;

namespace ATCX.Core.Tests;

public class ControllerVoiceStoreTests
{
    [Fact]
    public async Task SettingsRoundTripPreservesIndependentSelections()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var initial = await ControllerVoiceStore.LoadAsync(path);
            Assert.Empty(initial.Selections);
            initial.SetSelection(new(ControllerPosition.Tower, "tower-zh", "tower-en"));
            initial.SetSelection(new(ControllerPosition.Ground, "ground-zh", null));
            await ControllerVoiceStore.SaveAsync(path, initial);
            var loaded = await ControllerVoiceStore.LoadAsync(path);
            Assert.Equal("tower-en", loaded.GetVoice(ControllerPosition.Tower, SpeechLanguage.InternationalEnglish));
            Assert.Equal("ground-zh", loaded.GetVoice(ControllerPosition.Ground, SpeechLanguage.ChineseMandarin));
            Assert.Throws<InvalidOperationException>(() => loaded.GetVoice(ControllerPosition.Ground, SpeechLanguage.InternationalEnglish));
        }
        finally { File.Delete(path); }
    }
}
