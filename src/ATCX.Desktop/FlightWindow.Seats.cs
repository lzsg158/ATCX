using ATCX.Core.Continuity;
using ATCX.Speech.VoicePro;

namespace ATCX.Desktop;

public partial class FlightWindow
{
    private ReceiverStation? receivingStation;

    // Local, physically supervised simulation only. No setting can create
    // instructor authority. Default and independently injected controllers
    // must remain unchanged. A fresh desk is bound per Start/Resume.
    private ISimulationController? StartSeatCoordination()
    {
        if (controller is not InstructorSimulationController instructor ||
            Environment.GetEnvironmentVariable("ATCX_SUPERVISED_TRAINING") != "1" ||
            Environment.GetEnvironmentVariable("ATCX_SUPERVISED_SEATS") != "1") return controller;

        var desk = new SupervisedSeatDesk();
        receivingStation = new ReceiverStation(desk, InstructorPulse) { Owner = this };
        foreach (var station in OwnedWindows.OfType<InstructorStation>()) station.UseReceivingDesk(true);
        return new VoiceAutomaticSeatController(instructor, desk.Receivers);
    }

    private void StopSeatCoordination()
    {
        if (receivingStation is not { } station) return;
        receivingStation = null;
        station.Retire();
        foreach (var issuer in OwnedWindows.OfType<InstructorStation>()) issuer.UseReceivingDesk(false);
    }
}
