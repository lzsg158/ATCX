using ATCX.Core.Domain;
using ATCX.Speech;

namespace ATCX.Speech.Doubao;

/// <summary>
/// Explicit per-controller-seat voice assignments. No seat or language receives
/// an implicit default; every selection must be made by the user.
/// </summary>
public sealed record ControllerSeatVoiceSelection(
    ControllerPosition Position,
    string? ChineseVoiceId,
    string? EnglishVoiceId);

public sealed class ControllerVoiceAssignments
{
    private readonly Dictionary<ControllerPosition, ControllerSeatVoiceSelection> _selections = new();

    public IReadOnlyCollection<ControllerSeatVoiceSelection> Selections => _selections.Values;

    public void SetSelection(ControllerSeatVoiceSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        _selections[selection.Position] = selection;
    }

    public bool RemoveSelection(ControllerPosition position) => _selections.Remove(position);

    public string GetVoice(ControllerPosition position, SpeechLanguage language)
    {
        if (!_selections.TryGetValue(position, out var selection))
            throw new InvalidOperationException($"No voice selected for {position}. Please choose a voice in ATCX settings.");

        var voiceId = language == SpeechLanguage.ChineseMandarin
            ? selection.ChineseVoiceId
            : selection.EnglishVoiceId;

        if (string.IsNullOrWhiteSpace(voiceId))
            throw new InvalidOperationException(
                $"No {(language == SpeechLanguage.ChineseMandarin ? "Chinese" : "English")} voice selected for {position}.");

        return voiceId;
    }
}
