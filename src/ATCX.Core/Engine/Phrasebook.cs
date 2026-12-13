using ATCX.Core.Domain;

namespace ATCX.Core.Engine;

public static class Phrasebook
{
    public static string Reply(ControllerPosition position, PilotIntent intent, Language language)
    {
        if (language == Language.ChineseMandarin)
        {
            return intent switch
            {
                PilotIntent.RequestPushback => "已收到推出请求。正在核实机位及推出区域状态；本回复不是推出许可。",
                PilotIntent.RequestTaxi => "已收到滑行请求。正在核实滑行路线及地面交通；本回复不是滑行许可。",
                PilotIntent.RequestTakeoff => "已收到起飞请求。正在核实跑道状态及相关交通；本回复不是起飞许可。",
                PilotIntent.RequestLanding => "已收到着陆请求。正在核实跑道占用及进场交通；本回复不是着陆许可。",
                PilotIntent.RequestApproach => "已收到进近请求。请保持当前模拟状态，等待数据核实；本回复不是进近许可。",
                PilotIntent.RequestDescent => "已收到下降请求。正在核实高度限制及周边交通；本回复不是高度许可。",
                PilotIntent.RequestInformation => "请说明需要查询的机场或运行信息。",
                PilotIntent.Readback => "复诵已收到。请以当前有效指令为准。",
                _ => "未能识别请求，请使用标准航空通话用语重新说明。"
            };
        }

        return intent switch
        {
            PilotIntent.RequestPushback => "Pushback request received. Stand by for stand and ramp checks. This is not a clearance.",
            PilotIntent.RequestTaxi => "Taxi request received. Stand by for route and ground-traffic checks. This is not a clearance.",
            PilotIntent.RequestTakeoff => "Takeoff request received. Stand by for runway and traffic checks. This is not a takeoff clearance.",
            PilotIntent.RequestLanding => "Landing request received. Stand by for runway occupancy and arrival-traffic checks. This is not a landing clearance.",
            PilotIntent.RequestApproach => "Approach request received. Maintain your simulated state pending verification. This is not an approach clearance.",
            PilotIntent.RequestDescent => "Descent request received. Verify altitude constraints and traffic. This is not an altitude clearance.",
            PilotIntent.RequestInformation => "State the airport information you require.",
            PilotIntent.Readback => "Readback received. Follow the currently valid instruction.",
            _ => "Request not understood. Please use standard aviation phraseology."
        };
    }
}
