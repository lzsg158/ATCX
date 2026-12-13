using ATCX.Core.Domain;
using ATCX.Speech.Doubao;
namespace ATCX.Speech.Audio;

public sealed class VoicePreviewService(ITtsProvider provider, IAudioOutput output)
{
    public Task PreviewSeatAsync(ControllerVoiceAssignments assignments, ControllerPosition position,
        SpeechLanguage language, double speed = 1, CancellationToken ct = default)
        => PreviewAsync(assignments.GetVoice(position, language), language, speed, ct);

    public async Task PreviewAsync(string voiceId, SpeechLanguage language, double speed = 1,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(voiceId)) throw new ArgumentException("Select a voice first.");
        if (!double.IsFinite(speed) || speed < 0.5 || speed > 2) throw new ArgumentOutOfRangeException(nameof(speed));
        var text = language == SpeechLanguage.ChineseMandarin
            ? "这里是 ATCX，当前为模拟管制音色试听。"
            : "This is ATCX. You are listening to a simulated air traffic control voice preview.";
        var audio = await provider.SynthesizeAsync(new SpeechRequest(text, language, voiceId, speed), ct);
        using var stream = audio.Content;
        await output.PlayAsync(stream, audio.ContentType, ct);
    }
    public Task StopAsync(CancellationToken ct = default) => output.StopAsync(ct);
}
