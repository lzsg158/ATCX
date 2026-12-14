using ATCX.Core.Continuity;

namespace ATCX.Core.Control;

public sealed partial class ClearanceSession
{
    // Rejections at the provider boundary must be visible without forwarding
    // the attempted command to Issue/Cancel or changing the active mirror.
    internal bool DeclineVerticalEnvelope(SimulationInput input, DateTimeOffset now, ClearanceFailure failure)
    {
        switch (input)
        {
            case SimulationInput.Issue x when IsAltitude(x.Instruction):
                Journal(AltitudeAction.Issue, x.Id, x.Instruction, now, failure: failure);
                break;
            case SimulationInput.AmendAltitude x:
                Journal(AltitudeAction.Amend, x.NewId, x.Instruction, now, x.ExpectedId, failure);
                break;
            case SimulationInput.Readback x when IsAltitude(x.Echo):
                Journal(AltitudeAction.Readback, x.Id, x.Echo, now, failure: failure);
                break;
            case SimulationInput.Finish x when x.By is not null || IsAltitude(Current?.Instruction):
                Journal(AltitudeAction.Complete, x.Id, null, now, failure: failure);
                break;
            case SimulationInput.Cancel x when x.By is not null || IsAltitude(Current?.Instruction):
                Journal(AltitudeAction.Cancel, x.Id, null, now, failure: failure);
                break;
        }
        return false;
    }
}
