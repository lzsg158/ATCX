using ATCX.Core.Traffic;
using ATCX.Core.Domain;

namespace ATCX.Core.Engine;

public sealed class AtcEngine
{
    public AtcResponse Process(PilotRequest request, AircraftState aircraft, OperationalContext context,
        ITrafficPicture picture, DateTimeOffset now)
    {
        var traffic = SeatTraffic.Read(picture, request.Position, now);
        return Process(request, aircraft, context with
        {
            TrafficPictureFresh = context.TrafficPictureFresh && !traffic.Degraded && traffic.Alerts.Count == 0
        });
    }

    public AtcResponse Process(PilotRequest request, AircraftState aircraft, OperationalContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        var intent = IntentParser.Parse(request.Text, request.Language);
        var (status, reason) = SafetyGate.Evaluate(intent, aircraft, context);
        var phrase = Phrasebook.Reply(request.Position, intent, request.Language);
        if (request.Language == Language.InternationalEnglish)
            reason = status switch
            {
                DecisionStatus.Blocked when context.Authority != AuthorityMode.AuthorizedSimulation =>
                    "Read-only mode. No clearance issued.",
                DecisionStatus.Blocked => "Runway not confirmed clear.",
                DecisionStatus.NeedsData when !aircraft.Connected => "Aircraft data unavailable.",
                DecisionStatus.NeedsData => "Required operational data missing or unverified.",
                DecisionStatus.TrainingAdvisory => "Training only. No operational clearance.",
                _ => "Information only."
            };
        var prefix = status is DecisionStatus.Blocked or DecisionStatus.NeedsData
            ? request.Language == Language.ChineseMandarin ? $"安全提示：{reason} " : $"Safety advisory: {reason} "
            : string.Empty;

        return new AtcResponse(request.Callsign, request.Position, request.Language,
            intent, status, prefix + phrase, reason, IsOperationalClearance: false);
    }
}
