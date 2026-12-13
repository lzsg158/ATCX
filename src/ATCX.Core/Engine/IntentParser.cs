using ATCX.Core.Domain;

namespace ATCX.Core.Engine;

public static class IntentParser
{
    private static readonly (PilotIntent Intent, string[] Zh, string[] En)[] Rules =
    [
        (PilotIntent.RequestPushback, ["请求推出", "申请推出"], ["request pushback", "request startup"]),
        (PilotIntent.RequestTaxi, ["请求滑行", "申请滑行"], ["request taxi", "taxi clearance"]),
        (PilotIntent.RequestTakeoff, ["请求起飞", "申请起飞"], ["request takeoff", "ready for departure"]),
        (PilotIntent.RequestLanding, ["请求着陆", "申请落地"], ["request landing", "request to land"]),
        (PilotIntent.RequestApproach, ["请求进近", "申请进近"], ["request approach"]),
        (PilotIntent.RequestDescent, ["请求下降", "申请下降"], ["request descent", "request lower altitude"]),
        (PilotIntent.RequestInformation, ["天气", "风向", "跑道", "通播"], ["atis", "weather", "wind", "runway information"]),
        (PilotIntent.Readback, ["复诵", "明白", "收到"], ["read back", "wilco", "roger", "copied"])
    ];

    public static PilotIntent Parse(string? text, Language language)
    {
        if (string.IsNullOrWhiteSpace(text)) return PilotIntent.Unknown;
        var normalized = text.Trim().ToLowerInvariant();
        foreach (var rule in Rules)
        {
            var phrases = language == Language.ChineseMandarin ? rule.Zh : rule.En;
            if (phrases.Any(normalized.Contains)) return rule.Intent;
        }
        return PilotIntent.Unknown;
    }
}
