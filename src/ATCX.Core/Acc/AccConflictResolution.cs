namespace ATCX.Core.Acc;

public enum AccResolutionStatus { Unavailable, Monitoring, ManualReview, CandidateForReview }

/// <summary>Simulator geometry only. A model track is not a heading clearance or an aircraft command.</summary>
public sealed record AccResolutionReview(
    AccResolutionStatus Status, string Prompt, DateTimeOffset EvaluatedAtUtc,
    DateTimeOffset? OldestObservationUtc = null, string? OwnTrackId = null, string? OtherTrackId = null,
    CpaResult? Before = null, double? ModelTrackDegrees = null, CpaResult? After = null,
    int CheckedTrafficCount = 0)
{
    public bool RequiresControllerApproval => true;
}

/// <summary>
/// What-if review of the user's simulated track against the whole supplied picture, not
/// just the triggering pair. Reuses the radar detector, estimated turn rates and traffic TTL.
/// This does not check route, terrain, aircraft capability, sector authority or radio readback.
/// </summary>
internal sealed class AccConflictResolution(AccConflictDetector detector)
{
    // Smallest training deviation first; right wins a tie. Never alters an observed track.
    private static readonly int[] Offsets = [10, -10, 20, -20, 30, -30];
    private readonly Dictionary<string, AccRadarTrack> recent = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? lastEvaluation;

    public AccResolutionReview? Latest { get; private set; }
    public bool HasCurrentPicture { get; private set; }

    // Only this monitor's exact current result qualifies; not an approval or an issue operation.
    public bool IsCurrentForReview(AccResolutionReview? review, DateTimeOffset now) =>
        review is { Status: AccResolutionStatus.CandidateForReview, OldestObservationUtc: { } oldest } &&
        ReferenceEquals(review, Latest) && now >= review.EvaluatedAtUtc && TrafficAttribution.Fresh(oldest, now);

    public void Update(IReadOnlyList<AccRadarTrack> observations, IReadOnlyList<AccAircraftTrack> tracks,
        DateTimeOffset now)
    {
        HasCurrentPicture = false;
        Latest = Evaluate(observations, tracks, now);
    }

    private AccResolutionReview Evaluate(IReadOnlyList<AccRadarTrack> observations,
        IReadOnlyList<AccAircraftTrack> tracks, DateTimeOffset now)
    {
        AccResolutionReview Unavailable(string why) =>
            new(AccResolutionStatus.Unavailable, $"冲突建议暂停：{why}；保持联系并等待有效交通。", now);

        if (now < lastEvaluation) return Unavailable("评估时间倒退");
        lastEvaluation = now;
        foreach (var id in recent.Where(p => !TrafficAttribution.Fresh(p.Value.UpdatedAtUtc, now))
                     .Select(p => p.Key).ToArray())
            recent.Remove(id);

        if (observations.Count == 0 || observations.Count != tracks.Count)
            return Unavailable("缺少本机或周边航迹");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ownIndex = -1;
        var oldest = now;
        for (var i = 0; i < observations.Count; i++)
        {
            var sample = observations[i];
            if (!seen.Add(sample.TrackId)) return Unavailable("航迹编号重复");
            if (!TrafficAttribution.Fresh(sample.UpdatedAtUtc, now))
                return Unavailable("存在过期或未来时间的航迹");
            if (recent.TryGetValue(sample.TrackId, out var previous) &&
                (sample.UpdatedAtUtc < previous.UpdatedAtUtc ||
                 (sample.UpdatedAtUtc == previous.UpdatedAtUtc && sample != previous)))
                return Unavailable("迟到或矛盾的航迹");
            if (sample.GroundSpeedKnots is not double speed || !double.IsFinite(speed) || speed < 0 ||
                !double.IsFinite(sample.TrackDegrees) || sample.TrackDegrees is < 0 or > 360)
                return Unavailable("缺少有效地速或航迹方向");
            if (!double.IsFinite(sample.AltitudeFeet) || !double.IsFinite(sample.VerticalSpeedFpm) ||
                !double.IsFinite(sample.Position.Latitude) || sample.Position.Latitude is < -90 or > 90 ||
                !double.IsFinite(sample.Position.Longitude) || sample.Position.Longitude is < -180 or > 180)
                return Unavailable("航迹坐标、高度或垂直速度无效");
            if (sample.Source == AccTrafficSource.OwnAircraft)
            {
                if (ownIndex != -1) return Unavailable("本机身份不唯一");
                ownIndex = i;
            }
            if (sample.UpdatedAtUtc < oldest) oldest = sample.UpdatedAtUtc;
        }
        foreach (var sample in observations) recent[sample.TrackId] = sample;
        // A partial frame is not evidence that a blocker disappeared. Without an explicit
        // withdrawal marker, wait for another observation or the existing traffic TTL.
        if (recent.Keys.Any(id => !seen.Contains(id))) return Unavailable("刚观测到的航迹缺失");
        if (observations.Count < 2) return Unavailable("缺少周边航迹");
        HasCurrentPicture = true;
        if (ownIndex == -1) return Unavailable("没有本机航迹");

        var own = tracks[ownIndex];
        var traffic = tracks.Where(t => t != own).ToArray();
        AccAircraftTrack? primary = null;
        CpaResult before = default;
        var uncertain = false;
        foreach (var other in traffic)
        {
            if (!TryPredict(own, other, out var cpa))
            {
                HasCurrentPicture = false;
                return Unavailable("无法核算全部交通的 CPA");
            }
            var close = cpa.CurrentHorizontalNm <= detector.HorizontalThresholdNm &&
                cpa.CurrentVerticalFeet <= detector.VerticalThresholdFeet;
            if (close || (cpa.HorizontalNm <= detector.HorizontalThresholdNm &&
                          cpa.VerticalFeet <= detector.VerticalThresholdFeet))
            {
                if (primary is null || cpa.TimeMinutes < before.TimeMinutes ||
                    (cpa.TimeMinutes == before.TimeMinutes &&
                     StringComparer.OrdinalIgnoreCase.Compare(other.TrackId, primary.TrackId) < 0))
                    (primary, before) = (other, cpa);
            }
            else if (cpa.HorizontalNm <= detector.HorizontalThresholdNm &&
                     !SeparatedVertically(own, other))
                uncertain = true; // A vertical crossing may fall between now and horizontal CPA.
        }

        if (primary is null)
            return uncertain
                ? new(AccResolutionStatus.ManualReview, "人工复核垂直交叉：仅凭水平 CPA 无法排除间隔不足。", now, oldest, own.TrackId)
                : new(AccResolutionStatus.Monitoring, "本机：当前交通预测未触发解脱建议；继续监控。", now, oldest, own.TrackId);

        var pair = $"#{own.TrackId}/#{primary.TrackId}";
        if (own.GroundSpeedKnots > 0 && Math.Abs(own.TurnRateDegreesPerMinute) <= 0.01)
        {
            foreach (var offset in Offsets)
            {
                var model = own with { TrackDegrees = (own.TrackDegrees + offset + 360) % 360 };
                var acceptable = true;
                CpaResult after = default;
                foreach (var other in traffic)
                {
                    if (!TryPredict(model, other, out var check) || !OutsideEnvelope(model, other, check))
                    {
                        acceptable = false;
                        break;
                    }
                    if (other == primary) after = check;
                }
                if (acceptable && after.HorizontalNm > before.HorizontalNm)
                {
                    var prompt = $"模拟人工复核 {pair}：航迹假设 {model.TrackDegrees:000}°，" +
                        $"CPA {before.HorizontalNm:F1}→{after.HorizontalNm:F1} NM；须核对航路、性能与管制权，非许可。";
                    return new(AccResolutionStatus.CandidateForReview, prompt, now, oldest,
                        own.TrackId, primary.TrackId, before, model.TrackDegrees, after, traffic.Length);
                }
            }
        }

        return new(AccResolutionStatus.ManualReview,
            $"人工复核 {pair}：无通过全交通校验的航迹方案；保持联系，非许可。", now, oldest,
            own.TrackId, primary.TrackId, before);
    }

    private bool TryPredict(AccAircraftTrack a, AccAircraftTrack b, out CpaResult cpa) =>
        detector.TryCalculateCpa(a, b, out cpa) && double.IsFinite(cpa.HorizontalNm) &&
        double.IsFinite(cpa.TimeMinutes) && double.IsFinite(cpa.VerticalFeet) &&
        double.IsFinite(cpa.CurrentHorizontalNm) && double.IsFinite(cpa.CurrentVerticalFeet);

    // Conservative: require horizontal clearance for the entire prediction, or independent
    // vertical clearance throughout. Cover the full six-second sample lifetime and, on turns,
    // one extra five-second CPA sampling interval. These are simulator-only model margins.
    private bool OutsideEnvelope(AccAircraftTrack a, AccAircraftTrack b, CpaResult cpa)
    {
        var lagSeconds = Math.Abs(b.TurnRateDegreesPerMinute) > 0.01 ? 11 : 6;
        var bufferNm = (a.GroundSpeedKnots + b.GroundSpeedKnots) * lagSeconds / 3600;
        return cpa.HorizontalNm > detector.HorizontalThresholdNm + bufferNm || SeparatedVertically(a, b);
    }

    private bool SeparatedVertically(AccAircraftTrack a, AccAircraftTrack b)
    {
        var initial = a.AltitudeFeet - b.AltitudeFeet;
        var final = initial + (a.VerticalSpeedFpm - b.VerticalSpeedFpm) * detector.PredictionHorizonMinutes;
        var limit = detector.VerticalThresholdFeet +
            (Math.Abs(a.VerticalSpeedFpm) + Math.Abs(b.VerticalSpeedFpm)) * 6 / 60;
        return (initial > limit && final > limit) || (initial < -limit && final < -limit);
    }
}
