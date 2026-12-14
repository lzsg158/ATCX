using ATCX.Core.Control;
using ATCX.Core.Domain;

namespace ATCX.Speech.VoicePro;

public sealed partial class VoiceReadbackBridge
{
    partial void OnMismatch(ClearanceRecord issued, AviationPhrase? phrase, Language language,
        DateTimeOffset now, ref VoiceReadbackReply reply)
    {
        var control = Driver.Automation.Clearances;
        // No replay from a cache: the core decides whether its original message can
        // still be repeated. Recheck after the call as the review can interrupt it.
        if (!control.TryRequestRepeat(issued.Id, control.Flight.Callsign, now) && !Current(issued, now))
            return;

        var expected = issued.Instruction;
        var field = phrase switch
        {
            null => ("呼号、指令和全部参数", "callsign, instruction and all parameters"),
            _ when !string.Equals(phrase.Callsign, control.Flight.Callsign, StringComparison.OrdinalIgnoreCase)
                => ("呼号", "callsign"),
            { Frequency: not null } or { Station: not null } => ("频率、席位和指令", "frequency, station and instruction"),
            { FlightLevel: not null } => ("高度基准和英尺高度", "altitude reference and altitude in feet"),
            _ when phrase.Instruction?.Kind != expected.Kind => ("指令类型", "instruction type"),
            _ when phrase.Instruction.Runway != expected.Runway => ("跑道编号和左右标识", "runway and designator"),
            _ when phrase.Instruction.AltitudeFeet != expected.AltitudeFeet => ("高度及单位", "altitude and unit"),
            _ => ("航路、程序或路线编号", "route or procedure identifier")
        };
        reply = new(false, true, language == Language.ChineseMandarin
            ? $"复诵有误或不完整，请核对{field.Item1}，重新完整复诵。"
            : $"Incorrect or incomplete readback. Check {field.Item2}. Read back in full.");
    }
}
