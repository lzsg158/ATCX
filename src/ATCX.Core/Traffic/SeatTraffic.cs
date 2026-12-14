using ATCX.Core.Acc;
using ATCX.Core.Domain;

namespace ATCX.Core.Traffic;

/// <summary>Advisory only. A nearby scan never verifies a runway or grants authority.</summary>
public sealed record SeatTraffic(ControllerPosition Seat, int Observed, int Excluded,
    bool Degraded, IReadOnlyList<AccRadarTrack> Tracks)
{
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
        var tracks = nearby.Prepend(own).Where(t => Eligible(t, now)).Select(x => x.Track).ToArray();
        int excluded = nearby.Length + 1 - tracks.Length;
        return new(seat, nearby.Length, excluded, excluded != 0 || !frame.HasRecentSweep,
            Array.AsReadOnly(tracks));
    }

    internal static bool Eligible(TrafficTarget target, DateTimeOffset now) =>
        target.Confidence is OriginConfidence.Own or OriginConfidence.ProviderReported or OriginConfidence.Corroborated &&
        TrafficAttribution.Fresh(target.Track.UpdatedAtUtc, now) &&
        target.Track.GroundSpeedKnots is >= 0 and <= 1500 &&
        target.Track.AltitudeFeet is >= -2000 and <= 100000 &&
        KnownRate(target.Track.VerticalSpeedFpm);

    private static bool KnownRate(double? rate) => rate is >= -30000 and <= 30000;

    public string Describe(Language language) => language == Language.ChineseMandarin
        ? $"{Seat} · 交通 {Observed} · 仅供训练复核" + (Degraded ? $" · 降级，排除 {Excluded}，覆盖未核实" : "")
        : $"{Seat} · Traffic {Observed} · Training review only" +
          (Degraded ? $" · Degraded, {Excluded} excluded, coverage unverified" : "");
}
