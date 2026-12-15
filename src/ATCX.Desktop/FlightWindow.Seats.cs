using ATCX.Core.Continuity;
using ATCX.Speech.VoicePro;

namespace ATCX.Desktop;

public partial class FlightWindow
{
    private ReceiverStation? receivingStation;

    private (ISimulationRouteAuthority Authority, ISimulationRouteReviewer Reviewer)? routeServices;

    // Host-only registration. The two providers must be trusted independently.
    // No UI flag, plan import or credentials create either approval.
    public void RegisterReviewedRouteServices(ISimulationRouteAuthority authority, ISimulationRouteReviewer reviewer)
    {
        Dispatcher.VerifyAccess();
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(reviewer);
        if (ReferenceEquals(authority, reviewer))
            throw new ArgumentException("Use independent route services.", nameof(reviewer));
        if (session is not null || routeServices is not null)
            throw new InvalidOperationException("Register one route service pair before starting.");
        routeServices = (authority, reviewer);
    }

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
        IVoiceReadbackController source = instructor;
        if (routeServices is { } services)
            source = new VoiceReviewedRouteController(session!, services.Authority, services.Reviewer, instructor);
        return new VoiceAutomaticSeatController(source, desk.Receivers);
    }

    private void StopSeatCoordination()
    {
        if (receivingStation is not { } station) return;
        receivingStation = null;
        station.Retire();
        foreach (var issuer in OwnedWindows.OfType<InstructorStation>()) issuer.UseReceivingDesk(false);
    }
}
