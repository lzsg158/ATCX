using ATCX.Core.Acc;

namespace ATCX.Core.Airports;

public enum AirportFeatureKind { Runway, Taxiway, Apron, Terminal, Stand, HoldShortPoint, RestrictedArea }
public enum AirportDataTrust { Unknown, SyntheticTraining, ImportedUnverified, VerifiedOfficial }
public enum GroundMovementState { Unknown, Stationary, Taxiing, Holding, OnRunway }
public enum GroundAlertSeverity { Information, Caution, Warning, Critical }

public sealed record AirportDataProvenance(
    string DatasetVersion, string SourceName, string SourceUri,
    DateTimeOffset PublishedAtUtc, DateTimeOffset ImportedAtUtc,
    DateTimeOffset? ExpiresAtUtc, AirportDataTrust Trust);

public sealed record AirportFeature(
    string Id, AirportFeatureKind Kind, string Name,
    IReadOnlyList<GeoPoint> Geometry, string? Surface = null,
    string? LinkedTaxiwayId = null);

public sealed record AirportGroundDataset(
    string AirportIcao, AirportDataProvenance Provenance,
    IReadOnlyList<AirportFeature> Features)
{
    public bool IsFresh(DateTimeOffset now) =>
        Provenance.ExpiresAtUtc is null || now <= Provenance.ExpiresAtUtc.Value;

    public bool IsOperationallyTrusted(DateTimeOffset now) =>
        Provenance.ExpiresAtUtc is not null && IsFresh(now) &&
        Provenance.Trust == AirportDataTrust.VerifiedOfficial &&
        Features.Count > 0 && Features.All(f => f.Geometry.Count >= 1);
}

public sealed record GroundRouteNode(string Ident, GeoPoint Position, string? TaxiwayId = null,
    bool IsHoldShort = false, string? RunwayIdent = null);
public sealed record GroundRoute(string AirportIcao, string RouteId,
    IReadOnlyList<GroundRouteNode> Nodes, string DatasetVersion);

public sealed record AircraftGroundSnapshot(GeoPoint Position, double HeadingDegrees,
    double GroundSpeedKnots, bool OnGround, DateTimeOffset ObservedAtUtc);

public sealed record GroundTurnInstruction(int StepNumber, string Action,
    string TaxiwayOrTarget, double DistanceMeters, double BearingDegrees,
    string MessageZh, string MessageEn);

public sealed record GroundAlert(GroundAlertSeverity Severity, string Code,
    string MessageZh, string MessageEn, string? FeatureId = null);

public sealed record GroundGuidanceResult(GroundMovementState MovementState,
    GroundTurnInstruction? NextInstruction, double RouteProgressPercent,
    IReadOnlyList<GroundAlert> Alerts, bool GuidanceAvailable, string Status);

/// <summary>
/// Deterministic ground-route evaluator. It only provides simulator guidance; it never
/// issues taxi or runway clearances. Real-world safety depends on verified airport data
/// and live controller coordination, neither of which is inferred here.
/// </summary>
public sealed class GroundGuidanceEngine
{
    private static readonly TimeSpan TelemetryMaxAge = TimeSpan.FromSeconds(3);
    private const double HoldShortStopDistanceMeters = 25;

    public GroundGuidanceResult Evaluate(AirportGroundDataset dataset, GroundRoute route,
        AircraftGroundSnapshot aircraft, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(aircraft);
        var alerts = new List<GroundAlert>();

        if (!string.Equals(dataset.AirportIcao, route.AirportIcao, StringComparison.OrdinalIgnoreCase))
            return Unavailable("机场数据与路线机场不一致");
        if (!string.Equals(dataset.Provenance.DatasetVersion, route.DatasetVersion, StringComparison.Ordinal))
            return Unavailable("机场数据版本已变化，路线必须重新计算");
        if (!dataset.IsFresh(now))
            return Unavailable("机场数据已过期，停止提供滑行引导");
        if (route.Nodes.Count < 2 || route.Nodes.Any(n => !Valid(n.Position)))
            return Unavailable("路线缺少有效节点");
        if (!Valid(aircraft.Position) || !double.IsFinite(aircraft.HeadingDegrees) ||
            aircraft.HeadingDegrees is < 0 or >= 360 || !double.IsFinite(aircraft.GroundSpeedKnots) ||
            aircraft.GroundSpeedKnots < 0)
            return Unavailable("飞机遥测无效");
        if (now - aircraft.ObservedAtUtc > TelemetryMaxAge || aircraft.ObservedAtUtc > now)
            return Unavailable("飞机位置数据过期");

        var movement = !aircraft.OnGround ? GroundMovementState.Unknown :
            aircraft.GroundSpeedKnots < 1.5 ? GroundMovementState.Stationary :
            GroundMovementState.Taxiing;

        var nearest = Enumerable.Range(0, route.Nodes.Count)
            .Select(i => (Index: i, Distance: DistanceMeters(aircraft.Position, route.Nodes[i].Position)))
            .OrderBy(x => x.Distance).First();
        var index = Math.Min(nearest.Index, route.Nodes.Count - 2);
        var next = route.Nodes[index + 1];
        var distance = DistanceMeters(aircraft.Position, next.Position);
        var bearing = Bearing(aircraft.Position, next.Position);
        var delta = SignedAngle(bearing - aircraft.HeadingDegrees);
        var atHoldShort = next.IsHoldShort && distance <= HoldShortStopDistanceMeters;
        if (atHoldShort && aircraft.OnGround && aircraft.GroundSpeedKnots < 1.5)
            movement = GroundMovementState.Holding;
        var action = atHoldShort ? "Hold short" :
            Math.Abs(delta) < 18 ? "Continue" : delta > 0 ? "Turn right" : "Turn left";
        var target = next.TaxiwayId ?? next.Ident;
        var instruction = new GroundTurnInstruction(index + 1, action, target, distance, bearing,
            action switch
            {
                "Hold short" => $"停止滑行，在跑道等待点 {next.Ident} 前等待管制许可",
                "Turn right" => $"前方约{distance:F0}米右转，进入{target}",
                "Turn left" => $"前方约{distance:F0}米左转，进入{target}",
                _ => $"沿路线继续前往{target}"
            },
            action switch
            {
                "Hold short" => $"STOP. Hold short at {next.Ident}; wait for ATC clearance",
                "Turn right" => $"Turn right in {distance:F0} metres onto {target}",
                "Turn left" => $"Turn left in {distance:F0} metres onto {target}",
                _ => $"Continue to {target}"
            });

        foreach (var hold in dataset.Features.Where(f => f.Kind == AirportFeatureKind.HoldShortPoint))
        {
            if (hold.Geometry.Count == 0) continue;
            var d = DistanceMeters(aircraft.Position, hold.Geometry[0]);
            if (d <= 75)
                alerts.Add(new GroundAlert(GroundAlertSeverity.Warning, "HOLD_SHORT_NEAR",
                    $"接近跑道等待点 {hold.Name}，必须遵从塔台/地面管制指令",
                    $"Approaching runway holding point {hold.Name}; follow ATC instructions", hold.Id));
        }
        foreach (var area in dataset.Features.Where(f => f.Kind == AirportFeatureKind.RestrictedArea))
        {
            if (area.Geometry.Count >= 3 && Contains(area.Geometry, aircraft.Position))
                alerts.Add(new GroundAlert(GroundAlertSeverity.Critical, "RESTRICTED_AREA",
                    $"飞机位于限制区域 {area.Name} 内", $"Aircraft is inside restricted area {area.Name}", area.Id));
        }
        if (next.IsHoldShort)
            alerts.Add(new GroundAlert(GroundAlertSeverity.Warning,
                atHoldShort ? "HOLD_SHORT_STOP" : "ROUTE_HOLD_SHORT",
                atHoldShort
                    ? $"已到达跑道等待点 {next.Ident}：停止并等待塔台/地面管制许可"
                    : $"路线终点为等待点 {next.Ident}，必须在标记前停车，不得自行进入跑道",
                atHoldShort
                    ? $"At holding point {next.Ident}: STOP and wait for Ground/Tower clearance"
                    : $"Route ends at holding point {next.Ident}; stop before the marking and wait for ATC clearance"));

        if (!dataset.IsOperationallyTrusted(now))
            alerts.Add(new GroundAlert(GroundAlertSeverity.Caution, "UNVERIFIED_DATA",
                "机场地面数据未经官方核验：仅显示训练引导，不可视为真实滑行许可",
                "Airport ground data is unverified; training guidance only, not a taxi clearance"));
        var progress = Math.Clamp((double)nearest.Index / (route.Nodes.Count - 1) * 100, 0, 100);
        return new GroundGuidanceResult(movement, instruction, progress, alerts, true,
            dataset.IsOperationallyTrusted(now) ? "引导可用" : "训练数据：仅供模拟");
    }

    private static GroundGuidanceResult Unavailable(string reason) =>
        new(GroundMovementState.Unknown, null, 0, [new GroundAlert(GroundAlertSeverity.Warning,
            "GUIDANCE_UNAVAILABLE", reason, reason)], false, reason);

    private static bool Valid(GeoPoint p) => double.IsFinite(p.Latitude) && p.Latitude is >= -90 and <= 90 &&
        double.IsFinite(p.Longitude) && p.Longitude is >= -180 and <= 180;
    private static double DistanceMeters(GeoPoint a, GeoPoint b)
    {
        const double radius = 6371008.8;
        var p1 = a.Latitude * Math.PI / 180; var p2 = b.Latitude * Math.PI / 180;
        var dp = (b.Latitude - a.Latitude) * Math.PI / 180;
        var dl = (b.Longitude - a.Longitude) * Math.PI / 180;
        var h = Math.Pow(Math.Sin(dp / 2), 2) + Math.Cos(p1) * Math.Cos(p2) * Math.Pow(Math.Sin(dl / 2), 2);
        return radius * 2 * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }
    private static double Bearing(GeoPoint a, GeoPoint b)
    {
        var p1 = a.Latitude * Math.PI / 180; var p2 = b.Latitude * Math.PI / 180;
        var dl = (b.Longitude - a.Longitude) * Math.PI / 180;
        return (Math.Atan2(Math.Sin(dl) * Math.Cos(p2),
            Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dl)) * 180 / Math.PI + 360) % 360;
    }
    private static double SignedAngle(double angle) => (angle + 540) % 360 - 180;
    private static bool Contains(IReadOnlyList<GeoPoint> polygon, GeoPoint point)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i]; var b = polygon[j];
            if ((a.Latitude > point.Latitude) != (b.Latitude > point.Latitude) &&
                point.Longitude < (b.Longitude - a.Longitude) * (point.Latitude - a.Latitude) /
                (b.Latitude - a.Latitude) + a.Longitude) inside = !inside;
        }
        return inside;
    }
}
