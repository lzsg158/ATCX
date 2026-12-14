using ATCX.Core.Domain;
using ATCX.Core.Engine;

namespace ATCX.Core.Continuity;

// Optional user-entered rehearsal targets. Never derived from an unverified procedure.
public sealed record TrainingLevels(int CruiseFeet, int DescentFeet)
{
    public bool Valid => CruiseFeet <= 60000 && CruiseFeet > DescentFeet && DescentFeet > 0;
}

public sealed class FlightDialogue(FlightContinuityEngine session)
{
    private static readonly (FlightPhase Phase, string Zh, string En)[] Reports =
    [
        (FlightPhase.Pushback, "正在推出", "pushing back"),
        (FlightPhase.TaxiOut, "正在滑出", "taxiing out"),
        (FlightPhase.Takeoff, "开始起飞滑跑", "rolling"),
        (FlightPhase.Climb, "已离地", "airborne"),
        (FlightPhase.Cruise, "进入巡航", "established in cruise"),
        (FlightPhase.Descent, "开始下降", "descending"),
        (FlightPhase.Approach, "开始进近", "on approach"),
        (FlightPhase.Final, "最后进近", "on final"),
        (FlightPhase.Landing, "已接地", "touchdown"),
        (FlightPhase.TaxiIn, "已脱离跑道", "runway vacated"),
        (FlightPhase.Parked, "已停稳到位", "parked")
    ];

    private static readonly (string Zh, string En)[] Requests =
    [
        ("推出完成", "pushback complete"), ("到达等待点", "at holding point"),
        ("请求推出", "request pushback"), ("请求滑行", "request taxi"),
        ("请求起飞", "request takeoff"), ("请求爬升", "request climb"),
        ("请求下降", "request descent"), ("请求进近", "request approach"),
        ("请求着陆", "request landing"), ("收到", "roger"), ("重复", "say again"),
        ("进入等待", "established in hold"), ("退出等待", "leaving hold"),
        ("无法执行", "unable"), ("恢复正常", "resuming normal operations"),
        ("复飞", "going around"), ("中断起飞", "rejecting takeoff")
    ];

    public static string[] Vocabulary(Language language) =>
        Reports.Select(x => language == Language.ChineseMandarin ? x.Zh : x.En)
            .Concat(Requests.Select(x => language == Language.ChineseMandarin ? x.Zh : x.En)).ToArray();

    public FlightContact Receive(string text, Language language, DateTimeOffset now)
    {
        var cn = language == Language.ChineseMandarin;
        text = PilotSpeech.Recognize(text, 1f, language, session.Flight.Callsign) ?? text;
        var input = text.Trim().TrimEnd('.', '。', '!', '！').Trim();
        if (input.StartsWith(session.Flight.Callsign + " ", StringComparison.OrdinalIgnoreCase))
            input = input[(session.Flight.Callsign.Length + 1)..].Trim();
        if (cn) input = input.Replace(" ", "");
        bool Is(string zh, string en) => input.Equals(cn ? zh : en, StringComparison.OrdinalIgnoreCase);
        foreach (var line in Reports)
        {
            if (!Is(line.Zh, line.En)) continue;
            if ((line.Phase == FlightPhase.Climb && session.Phase is FlightPhase.Approach or FlightPhase.Final) ||
                (line.Phase == FlightPhase.TaxiOut && session.Phase == FlightPhase.Takeoff))
                return session.Contact(now, language, "请明确报告复飞或中断起飞。", "Confirm go-around or rejected takeoff.");
            return session.Report(line.Phase, now, language);
        }
        if (Is("进入等待", "established in hold")) return session.SetHolding(true, now, language);
        if (Is("退出等待", "leaving hold")) return session.SetHolding(false, now, language);
        if (Is("无法执行", "unable")) return session.SetUnable(true, now, language);
        if (Is("恢复正常", "resuming normal operations")) return session.SetUnable(false, now, language);
        if (Is("推出完成", "pushback complete")) return session.GroundReport(false, now, language);
        if (Is("到达等待点", "at holding point")) return session.GroundReport(true, now, language);
        if (Is("复飞", "going around") && session.Phase is FlightPhase.Approach or FlightPhase.Final)
            return session.Report(FlightPhase.Climb, now, language);
        if (Is("中断起飞", "rejecting takeoff") && session.Phase == FlightPhase.Takeoff)
            return session.Report(FlightPhase.TaxiOut, now, language);
        if (Is("重复", "say again")) return session.Contact(now, language);
        if (Is("请求爬升", "request climb"))
            return session.Contact(now, language, "收到爬升请求，核实高度限制，未签发许可。", "Climb request received. Verify restrictions. No clearance issued.");

        // A request is not a report. Reuse the existing read-only gate for every request.
        var status = session.Contact(now, language);
        var request = new PilotRequest(session.Flight.Callsign, input, language, status.Seat);
        var context = new OperationalContext(null, null, false, null, false, false, false, AuthorityMode.SimulationOnly);
        var engine = new AtcEngine();
        var reply = session.Traffic is { } traffic
            ? engine.Process(request, new AircraftState(false), context, traffic, now)
            : engine.Process(request, new AircraftState(false), context);
        return session.Contact(now, language, cn ? reply.Message : "", cn ? "" : reply.Message);
    }
}
