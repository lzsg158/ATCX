using System.IO;
using System.Windows;
using System.Windows.Threading;
using ATCX.Core.Airports;
using ATCX.Core.Continuity;

namespace ATCX.Desktop;

public partial class MainWindow
{
    private FlightSample? latestGroundSample;
    private GroundDeployment? approvedGround;

    // Called by trusted application composition only. UI choices and files are not approvals.
    public void RegisterGroundDeployment(GroundDeployment deployment)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        if (approvedGround != null || flightWindow != null)
            throw new InvalidOperationException("Register one ground service before the flight.");
        approvedGround = deployment;
    }

    private void PaintGround()
    {
        if (airportGroundMapWindow is not { } map) return;
        var now = DateTimeOffset.UtcNow;
        var aircraft = latestGroundSnapshot;
        if (aircraft is not null && (now - aircraft.ObservedAtUtc).TotalSeconds is < 0 or > 3)
            aircraft = null;
        var scene = approvedGround is { } deployment
            ? flightWindow?.GroundView(deployment, latestGroundSample, aircraft, now)
            : null;
        var dataset = scene is null ? approvedGround?.Current(now) : scene.Airport;
        map.UpdateScene(dataset, scene?.Route, aircraft, scene?.Guidance);
    }
}

public partial class FlightWindow
{
    private FlightAutomation? groundOwner;
    private GroundOperations? groundOperations;

    internal GroundScene? GroundView(GroundDeployment deployment, FlightSample? frame,
        AircraftGroundSnapshot? position, DateTimeOffset now)
    {
        if (driver is null) { groundOperations = null; groundOwner = null; return null; }
        if (!ReferenceEquals(driver.Automation, groundOwner))
        {
            groundOwner = driver.Automation;
            groundOperations = new(groundOwner, deployment);
        }
        return groundOperations!.Observe(frame, position, now);
    }
}

public partial class AirportGroundMapWindow
{
    private GroundDeployment? service;
    private Action? refresh;
    private readonly DispatcherTimer monitor = new() { Interval = TimeSpan.FromMilliseconds(500) };

    internal void BindGround(GroundDeployment? deployment, Action repaint)
    {
        service = deployment;
        refresh = repaint;
        monitor.Tick += (_, _) => refresh?.Invoke();
        Closed += (_, _) => { monitor.Stop(); refresh = null; };
        monitor.Start();
    }

    private async void ActivateGround(object sender, RoutedEventArgs e)
    {
        if (service is null) { ReviewStatus.Text = "未注册可信数据审核服务。"; return; }
        var open = new Microsoft.Win32.OpenFileDialog { Filter = "Reviewed ground package (*.json)|*.json" };
        if (open.ShowDialog(this) != true) return;
        var revision = service.Revision;
        try
        {
            await using var file = new FileStream(open.FileName, FileMode.Open, FileAccess.Read, FileShare.Read,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (file.Length is 0 or > 8388608) throw new InvalidDataException();
            var bytes = new byte[checked((int)file.Length)];
            await file.ReadExactlyAsync(bytes);
            if (refresh is null || service.Revision != revision) return;
            ReviewStatus.Text = service.Activate(bytes, DateTimeOffset.UtcNow)
                ? "已启用经过审核的模拟数据。原路线失效。" : "审核未通过或版本重复，未替换。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { ReviewStatus.Text = "未能读取审核包，未替换。"; }
        refresh?.Invoke();
    }

    private void RollbackGround(object sender, RoutedEventArgs e)
    {
        ReviewStatus.Text = service?.Rollback(DateTimeOffset.UtcNow) == true
            ? "已回滚经重新核验的模拟版本，须重新发令。" : "没有可用的已审核历史版本。";
        refresh?.Invoke();
    }
}
