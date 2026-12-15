using ATCX.Core.Acc;
using ATCX.Core.Domain;

namespace ATCX.Core.Traffic;

/// <summary>Advisory only. A nearby scan never verifies a runway or grants authority.</summary>
public sealed record SeatTraffic(ControllerPosition Seat, int Observed, int Excluded,
    bool Degraded, IReadOnlyList<AccRadarTrack> Tracks)
{
    // Bound all-pairs work; mark any truncated sector picture as degraded.
    public const int MaxPredictionTracks = 96;
    public IReadOnlyList<ConflictAlert> Alerts { get; private init; } = [];
    private static readonly AccConflictDetector Detector = new();

    public static SeatTraffic Read(ITrafficPicture picture, ControllerPosition seat, DateTimeOffset now)
    {
        var frame = picture.Read();
        var own = frame.Targets.SingleOrDefault(x => x.Confidence == OriginConfidence.Own);
        var range = seat switch
        {
            ControllerPosition.Clearance => 3,
            ControllerPosition.Ground => 5,
            ControllerPosition.Tower => 15,
            ControllerPosition.Departure => 60,
            ControllerPosition.Approach => 60,
            ControllerPosition.Center => 110,
            _ => throw new ArgumentOutOfRangeException(nameof(seat))
        };
        if (own == null || now - frame.AsOfUtc > TimeSpan.FromSeconds(6) ||
            !TrafficAttribution.Fresh(own.Track.UpdatedAtUtc, now))
            return new(seat, 0, frame.Targets.Count, true, []);
        var nearby = frame.Targets.Where(t => t != own &&
            AccConflictDetector.DistanceNm(own.Track.Position, t.Track.Position) <= range).ToArray();
        var tracks = Eligible(own, now)
            ? nearby.Where(t => Eligible(t, now))
                .OrderBy(t => AccConflictDetector.DistanceNm(own.Track.Position, t.Track.Position))
                .Prepend(own).Take(MaxPredictionTracks).Select(x => x.Track).ToArray()
            : Array.Empty<AccRadarTrack>();
        int excluded = nearby.Length + 1 - tracks.Length;
        var projected = tracks.Select(t => new AccAircraftTrack(t.Callsign, t.Position, t.AltitudeFeet,
            t.GroundSpeedKnots!.Value, t.TrackDegrees, VerticalSpeedFpm: Rate(t.VerticalSpeedFpm))
            { TrackId = t.TrackId }).ToArray();
        var alerts = Detector.Detect(projected)
            .OrderByDescending(a => a.Level).ThenBy(a => a.TimeToClosestPointMinutes).ToArray();
        return new(seat, nearby.Length, excluded, excluded != 0 || !frame.HasRecentSweep || frame.MissingPeers != 0,
            Array.AsReadOnly(tracks)) { Alerts = Array.AsReadOnly(alerts) };
    }

    private static double Rate(double? rate) => rate!.Value;

    public static bool Eligible(TrafficTarget target, DateTimeOffset now) =>
        target.Confidence is OriginConfidence.Own or OriginConfidence.ProviderReported or OriginConfidence.Corroborated &&
        !target.MotionSuspect && TrafficAttribution.Fresh(target.Track.UpdatedAtUtc, now) &&
        target.Track.GroundSpeedKnots is >= 0 and <= 1500 &&
        target.Track.AltitudeFeet is >= -2000 and <= 100000 &&
        KnownRate(target.Track.VerticalSpeedFpm);

    private static bool KnownRate(double? rate) => rate is >= -30000 and <= 30000;

    public string Describe(Language language)
    {
        var summary = language == Language.ChineseMandarin
        ? $"{Seat} · 交通 {Observed} · 仅供训练复核" + (Degraded ? $" · 降级，排除 {Excluded}，覆盖未核实" : "")
        : $"{Seat} · Traffic {Observed} · Training review only" +
          (Degraded ? $" · Degraded, {Excluded} excluded, coverage unverified" : "");
        var top = Alerts.FirstOrDefault(a => a.TrackIdA == "MSFS-USER-AIRCRAFT" ||
            a.TrackIdB == "MSFS-USER-AIRCRAFT") ?? Alerts.FirstOrDefault();
        if (top == null) return summary;
        var close = top.HorizontalNm <= Detector.HorizontalThresholdNm &&
            top.VerticalFeet <= Detector.VerticalThresholdFeet;
        string label = language == Language.ChineseMandarin
            ? (close ? "接近提示" : "预计冲突") : (close ? "Proximity" : "Predicted conflict");
        return $"{summary} · {label} {top.CallsignA}/{top.CallsignB} · " +
            $"{top.HorizontalNm:F1} NM / {top.VerticalFeet:F0} ft · CPA {top.TimeToClosestPointMinutes:F1} min";
    }
}
