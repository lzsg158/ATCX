using ATCX.Core.Domain;

namespace ATCX.Core.Engine;

public sealed class AtcEngine
{
    public AtcResponse Process(PilotRequest request, AircraftState aircraft, OperationalContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        var intent = IntentParser.Parse(request.Text, request.Language);
        var (status, reason) = SafetyGate.Evaluate(intent, aircraft, context);
        var phrase = Phrasebook.Reply(request.Position, intent, request.Language);
        var prefix = status is DecisionStatus.Blocked or DecisionStatus.NeedsData
            ? request.Language == Language.ChineseMandarin ? $"安全提示：{reason} " : $"Safety advisory: {reason} "
            : string.Empty;

        return new AtcResponse(request.Callsign, request.Position, request.Language,
            intent, status, prefix + phrase, reason, IsOperationalClearance: false);
    }
}
