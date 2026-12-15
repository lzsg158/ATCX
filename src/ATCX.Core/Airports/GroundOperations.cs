using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;

namespace ATCX.Core.Airports;

public sealed record GroundScene(AirportGroundDataset? Airport, GroundRoute? Route,
    GroundGuidanceResult Guidance, RunwayStatus? TowerStatus = null, ClearanceKind? TowerAction = null);

/// <summary>Read-only on the flight dispatcher after the Core heartbeat. No authority by geography,
/// route completion, stand proximity, runway vacancy, radio playback or position report.</summary>
public sealed class GroundOperations(FlightAutomation host, GroundDeployment deployment)
{
    private readonly GroundGuidanceEngine guidance = new();
    private long lastId = -1;
    private int segment;
    private long closedThrough = -1;
    private DateTimeOffset watermark;
    private AircraftGroundSnapshot? previous;

    // A trusted controller returns this candidate to the existing driver. Ground cannot
    // amend in place. Cancel the old ID, then issue a new route and obtain fresh readback.
    public static SimulationInput.Issue? Assign(GroundDeployment deployment, SimulationFrame frame,
        long id, ClearanceInstruction instruction, OperationalContext evidence)
    {
        if (instruction is null ||
            (instruction.Kind == ClearanceKind.Pushback && frame.State.Phase != FlightPhase.AtStand) ||
            frame.Owner != ControllerPosition.Ground || !frame.Connected || frame.Target != null ||
            frame.State.IsHolding || frame.State.Unable || frame.Current?.Status is
                ClearanceStatus.Active or ClearanceStatus.Executing or ClearanceStatus.AwaitingReadback ||
            id <= (frame.Current?.Id ?? 0) || frame.State.CapturedAt <= deployment.Activated ||
            evidence is not { Authority: AuthorityMode.AuthorizedSimulation, TrafficPictureFresh: true,
                WeatherCurrent: true, RunwayStatusVerified: true, TaxiRouteVerified: true } ||
            frame.Observation is not { Mode: TrackingMode.Simulator, Sample.OnGround: true } ||
            deployment.Resolve(frame.State.Flight, frame.State.Phase, instruction, frame.State.CapturedAt) is not { } route ||
            evidence.AirportIcao != route.AirportIcao) return null;
        return new(frame, id, instruction, evidence);
    }

    public static SimulationInput.Cancel? Revoke(SimulationFrame frame, long expectedId) =>
        frame.Owner == ControllerPosition.Ground && frame.Current is
            { Owner: ControllerPosition.Ground, Status: ClearanceStatus.AwaitingReadback or ClearanceStatus.Active,
              Instruction.Kind: ClearanceKind.Pushback or ClearanceKind.Taxi } item &&
        frame.HandoffId == item.OwnerRevision && item.Id == expectedId ? new(frame, expectedId) : null;

    public GroundScene Observe(FlightSample? source, AircraftGroundSnapshot? aircraft, DateTimeOffset now)
    {
        var record = host.Clearances.Current;
        var data = deployment.Current(now);
        var session = host.Session;
        GroundScene Block(string code, string zh, string en, bool retire = false,
            RunwayStatus? runway = null, ClearanceKind? action = null)
        {
            if (retire && record != null) closedThrough = Math.Max(closedThrough, record.Id);
            var status = zh + " / " + en;
            return new(data, null, new(GroundMovementState.Unknown, null, 0,
                [new(retire ? GroundAlertSeverity.Critical : GroundAlertSeverity.Warning, code, zh, en)],
                false, status), runway, action);
        }
        if (now < watermark) return Block("STALE", "时钟回退，请复核", "Late event; verify", true);
        watermark = now;
        if (data is null) return Block("NO_REVIEW", "机场资料尚未审核或已失效", "No current airport review", true);
        var airport = session.Phase is FlightPhase.TaxiIn or FlightPhase.Landing or FlightPhase.Parked ?
            session.Flight.Destination : session.Flight.Origin;
        if (data.AirportIcao != airport)
            return Block("WRONG_AIRPORT", "机场不符，暂停引导", "Airport mismatch", true) with { Airport = null };

        var observed = session.Inputs.Observe(now);
        if (source is not { OnGround: true, Simulator.CanCorrelate: true } ||
            observed.Mode != TrackingMode.Simulator || !ReferenceEquals(source, observed.Sample) ||
            aircraft is not { OnGround: true, HeadingDegrees: >= 0 and < 360,
                Position.Latitude: >= -90 and <= 90, Position.Longitude: >= -180 and <= 180 } ||
            aircraft.ObservedAtUtc != source.At || aircraft.GroundSpeedKnots != source.GroundSpeedKnots ||
            now - source.At > TimeSpan.FromSeconds(3))
            return Block("NO_FIX", "位置或机模来源无效", "Ground position unverified", true);
        if (record?.Status is ClearanceStatus.Active or ClearanceStatus.Executing or ClearanceStatus.AwaitingReadback
            && !host.Clearances.MatchesGroundSource(observed, now))
            return Block("CHANGED_SOURCE", "来源变化，请重新核对", "Source changed; verify again", true);
        var here = aircraft.Position;
        foreach (var feature in data.Features.Where(x => x.Kind == AirportFeatureKind.RestrictedArea))
            if (GroundBoundary.Intersects(here, here, feature.Geometry))
                return Block("RESTRICTED_AREA", "停止：进入限制区域", "STOP: restricted area", true);

        if (!host.Clearances.Connected || host.Handoffs.IsPending || session.Unable || session.IsHolding)
            return Block("LINK", "停止：请核对管制状态", "STOP: verify controller state", true);
        if (record is not null && record.Id > closedThrough && record.IssuedAt > deployment.Activated &&
            record.IssuedAt <= now && record.UpdatedAt <= now && now < record.ExpiresAt &&
            record.Owner == host.Handoffs.Owner && record.OwnerRevision == host.Handoffs.Id &&
            record is { Owner: ControllerPosition.Tower, Status: ClearanceStatus.Active or ClearanceStatus.Executing,
                Instruction.Kind: ClearanceKind.Cross or ClearanceKind.Takeoff, Instruction.Runway: { } strip } &&
            data.Features.Any(f => f.Kind == AirportFeatureKind.Runway && f.Name == strip))
        {
            if (data.Features.Any(f => f.Kind == AirportFeatureKind.Runway &&
                !RunwaySafetyGate.SameStrip(airport, strip, airport, f.Name) &&
                GroundBoundary.Intersects(here, here, f.Geometry)))
                return Block("WRONG_STRIP", "跑道不符，核对位置", "Wrong runway; verify position", true);
            var state = host.Runway.Inspect(airport, strip, now);
            var valid = record.Status == ClearanceStatus.Executing
                ? state == RunwayStatus.Occupied : state == RunwayStatus.Reserved;
            // No directional arrows or synthetic movement transitions even during a real Core reservation.
            return valid
                ? Block("TOWER", $"仅显示塔台模拟状态：{strip} {record.Instruction.Kind} {state}",
                    $"Tower simulation status only: {strip} {record.Instruction.Kind} {state}",
                    runway: state, action: record.Instruction.Kind)
                : Block("RUNWAY_BLOCKED", $"跑道不可用：{state}", $"Runway unavailable: {state}", true, state);
        }

        foreach (var f in data.Features.Where(x => x.Kind == AirportFeatureKind.Runway))
            if (GroundBoundary.Intersects(here, here, f.Geometry))
                return Block("RUNWAY", "停止：没有可核实的跑道许可", "STOP: runway entry unverified", true,
                    host.Runway.Inspect(airport, f.Name, now));

        var hold = data.Features.FirstOrDefault(f => f.Kind == AirportFeatureKind.HoldShortPoint &&
            GroundBoundary.Distance(here, f.Geometry[0], f.Geometry[0]) <= 25);
        if (hold is not null)
            return Block("HOLD_SHORT_STOP", "停止：到达等待点，请联系塔台", "STOP: hold short; contact Tower",
                record?.Owner == ControllerPosition.Ground);

        if (record is not { Owner: ControllerPosition.Ground, Status: ClearanceStatus.Active } ||
            record.Id <= closedThrough || record.IssuedAt <= deployment.Activated ||
            record.UpdatedAt > now || record.IssuedAt > now || now >= record.ExpiresAt ||
            record.Owner != host.Handoffs.Owner || record.OwnerRevision != host.Handoffs.Id ||
            record.Phase != session.Phase || deployment.Resolve(session.Flight, session.Phase,
                record.Instruction, now) is not { } route)
            return Block("NO_ROUTE", "等待当前地面许可和完整复诵", "Await current Ground clearance and readback");
        var nodes = route.Nodes;
        if (record.Id != lastId)
        {
            lastId = record.Id;
            previous = null;
            segment = 0;
            if (GroundBoundary.Distance(here, nodes[0].Position, nodes[0].Position) > 20)
                return Block("WRONG_START", "请重新核对滑行起点", "Verify route origin", true);
        }
        if (previous is { } old && (aircraft.ObservedAtUtc < old.ObservedAtUtc ||
            aircraft.ObservedAtUtc == old.ObservedAtUtc && aircraft != old ||
            aircraft.ObservedAtUtc - old.ObservedAtUtc > TimeSpan.FromSeconds(3) ||
            data.Features.Any(f => f.Kind is AirportFeatureKind.Runway or AirportFeatureKind.RestrictedArea &&
                GroundBoundary.Intersects(old.Position, here, f.Geometry))))
            return Block("DISCONTINUITY", "停止：位置不连续或越界", "STOP: position discontinuity or boundary crossed", true);
        previous = aircraft;
        var target = nodes[segment + 1];
        if (GroundBoundary.Distance(here, nodes[segment].Position, target.Position) > 20)
            return Block("OFF_ROUTE", "停止：偏离路线", "STOP: off route", true);
        if (GroundBoundary.Distance(here, target.Position, target.Position) <= 8)
        {
            if (segment == nodes.Count - 2)
                return Block("END", "到达终点，停止并核对", "STOP: endpoint, verify position", true);
            target = nodes[++segment + 1];
        }
        if (data.Features.Any(f => f.Kind is AirportFeatureKind.Runway or AirportFeatureKind.RestrictedArea &&
            GroundBoundary.Intersects(here, target.Position, f.Geometry)))
            return Block("BLOCKED", "停止：滑行路径越界", "STOP: unsafe route segment", true);

        // A two-node view avoids the older nearest-node heuristic skipping an intermediate turn.
        var next = guidance.Evaluate(data, route with { Nodes = [nodes[segment], target] }, aircraft, now);
        if (!next.GuidanceAvailable || next.Alerts.Any(a => a.Severity == GroundAlertSeverity.Critical))
            return Block("BLOCKED", "停止：引导不可用", "STOP: guidance unavailable", true);
        var progress = 100d * segment / (nodes.Count - 1);
        return new(data, route, next with { RouteProgressPercent = progress,
            NextInstruction = next.NextInstruction! with { StepNumber = segment + 1 } });
    }
}
