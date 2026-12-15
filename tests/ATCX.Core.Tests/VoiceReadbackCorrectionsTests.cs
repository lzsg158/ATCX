using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class VoiceReadbackCorrectionsTests
{
    private const Language En = ReadbackScenario.En;
    private const Language Zh = ReadbackScenario.Zh;
    private static readonly DateTimeOffset At = ReadbackScenario.At;

    [Theory]
    [InlineData(FlightPhase.AtStand, En, "CCA1235 route R1", "callsign")]
    [InlineData(FlightPhase.AtStand, Zh, "国航幺两三四 航路R2", "路线编号")]
    [InlineData(FlightPhase.AtStand, Zh, "国航幺两三四 同意推出R1", "指令类型")]
    [InlineData(FlightPhase.AtStand, En, "CCA1234 route", "all parameters")]
    [InlineData(FlightPhase.Cruise, En, "CCA1234 descend to 8000 feet", "altitude and unit")]
    [InlineData(FlightPhase.Cruise, Zh, "国航幺两三四 下降至高度层070", "高度基准")]
    [InlineData(FlightPhase.Cruise, Zh, "国航幺两三四 联系塔台118.1", "频率")]
    [InlineData(FlightPhase.Cruise, En, "CCA1234 maintain 7000 feet", "instruction type")]
    [InlineData(FlightPhase.TaxiOut, En, "CCA1234 runway 17R cleared for takeoff", "runway")]
    [InlineData(FlightPhase.TaxiOut, Zh, "国航幺两三四 跑道17左可以落地", "指令类型")]
    public void NamesFieldAndRequestsOriginalThroughCoreWithoutAddingAnyTime(FlightPhase phase,
        Language language, string wrong, string field)
    {
        var s = new ReadbackScenario(phase);
        var ticket = s.Capture();
        var reply = s.Bridge.Submit(ticket, 1, ReadbackScenario.Echo(wrong), language, At);
        Assert.False(reply.Accepted);
        Assert.True(reply.Repeat);
        Assert.Contains(field, reply.Message);
        Assert.Contains(language == Zh ? "重新完整复诵" : "Read back in full", reply.Message);
        Assert.Same(ticket.Issued, s.Core.Current);
        Assert.Equal(0, s.Calls);
        var prompt = s.Bridge.Driver.Tick(At.AddSeconds(1), language);
        Assert.Contains(language == Zh ? "模拟指令1" : "Simulation instruction 1", prompt!.Message);
        Assert.Same(ticket.Issued, s.Core.Current);
        Assert.Null(s.Core.GetVerifiedAltitude(At.AddSeconds(1)));
    }

    [Fact]
    public void UncertainVoiceCannotAutoFillOrAcknowledgeButFreshTypedEchoCan()
    {
        var s = new ReadbackScenario();
        var ticket = s.Capture();
        var uncertain = ReadbackScenario.Echo() with { Confidence = null };
        Assert.True(s.Bridge.Submit(ticket, 1, uncertain, En, At).Repeat);
        Assert.False(s.Bridge.SubmitText(ticket, 1, ReadbackScenario.Correct, En, At).Accepted);
        Assert.False(s.Bridge.SubmitText(s.Capture(), 1, "roger", En, At).Accepted);
        Assert.Equal(0, s.Calls);
        Assert.True(s.Bridge.SubmitText(s.Capture(), 1, "国航幺两三四 航路 R1", Zh, At).Accepted);
        Assert.Equal(ClearanceStatus.Active, s.Core.Current!.Status);
        Assert.Equal(1, s.Calls);
    }

    [Fact]
    public void CannotRepeatOrExtendExpiredInstruction()
    {
        var s = new ReadbackScenario();
        var ticket = s.Capture();
        var deadline = ticket.Issued.ExpiresAt;
        var answer = s.Bridge.SubmitText(ticket, 1, "CCA1234 route R2", En, deadline);
        Assert.False(answer.Accepted || answer.Repeat);
        Assert.Contains("reissue", answer.Message);
        var call = s.Bridge.Driver.Tick(deadline, En);
        Assert.Equal(ClearanceStatus.Expired, s.Core.Current!.Status);
        Assert.DoesNotContain("route R1", call!.Message);
        Assert.Null(s.Bridge.Capture(ticket.Issued, 2, deadline));
    }
}
