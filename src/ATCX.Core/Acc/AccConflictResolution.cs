namespace ATCX.Core.Acc;

public enum AccResolutionStatus { Unavailable, Monitoring, ManualReview, CandidateForReview }

/// <summary>
/// Per-frame assertion from a trusted simulation provider, never inferred from cached radar
/// tracks. ExpectedTrackIds is the upstream full-coverage manifest (including ownship), not
/// a list reconstructed after filtering. Generation increases on reconnect; Sequence
/// increases within that generation. Missing evidence means observation only.
/// </summary>
public sealed record AccTrafficCoverage(
    string Provider, long Generation, long Sequence, DateTimeOffset CapturedAtUtc,
    bool IsTrusted, bool IsComplete, IReadOnlyList<string> ExpectedTrackIds);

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
    private DateTimeOffset? lostAt;
    private string? provider;
    private long generation, sequence;
    private DateTimeOffset lastCapture;
    // Unverified radar updates must not influence turn estimates on a verified recovery.
    private AccTurnRateEstimator verifiedTurns = new();

    public AccResolutionReview? Latest { get; private set; }
    public IReadOnlyList<AccAircraftTrack>? VerifiedTracks { get; private set; }
    public bool HasCurrentPicture => VerifiedTracks is not null;

    // Only this monitor's exact current result qualifies; not an approval or an issue operation.
    public bool IsCurrentForReview(AccResolutionReview? review, DateTimeOffset now) =>
        review is { Status: AccResolutionStatus.CandidateForReview, OldestObservationUtc: { } oldest } &&
        ReferenceEquals(review, Latest) && now >= review.EvaluatedAtUtc && TrafficAttribution.Fresh(oldest, now);

    public void Update(IReadOnlyList<AccRadarTrack> observations, IReadOnlyList<AccAircraftTrack> tracks,
        DateTimeOffset now, AccTrafficCoverage? coverage)
    {
        VerifiedTracks = null;
        Latest = Evaluate(observations, tracks, now, coverage);
        if (HasCurrentPicture)
            lostAt = null;
        else if (lostAt is null)
        {
            // Reject cached pre-loss tracks, but do not chase arrival time during repeated
            // polling: a new complete snapshot can legitimately arrive with some latency.
            lostAt = lastEvaluation;
            verifiedTurns = new();
        }
    }

    private AccResolutionReview Evaluate(IReadOnlyList<AccRadarTrack> observations,
        IReadOnlyList<AccAircraftTrack> tracks, DateTimeOffset now, AccTrafficCoverage? coverage)
    {
        AccResolutionReview Unavailable(string why) =>
            new(AccResolutionStatus.Unavailable, $"冲突建议暂停：{why}；请人工复核，非许可。", now);

        if (now < lastEvaluation) return Unavailable("评估时间倒退");
        lastEvaluation = now;
        if (coverage is not { IsTrusted: true, ExpectedTrackIds: not null } ||
            string.IsNullOrWhiteSpace(coverage.Provider) || coverage.Generation <= 0 || coverage.Sequence <= 0 ||
            !TrafficAttribution.Fresh(coverage.CapturedAtUtc, now))
            return Unavailable("缺少可信的完整交通快照");

        if (coverage.Generation < generation || coverage.CapturedAtUtc < lastCapture ||
            (coverage.Generation == generation && (coverage.Provider != provider || coverage.Sequence <= sequence)))
            return Unavailable("交通快照来源冲突、重复或倒序");
        if (coverage.Generation != generation)
        {
            recent.Clear();
            verifiedTurns = new();
        }
        (provider, generation, sequence, lastCapture) =
            (coverage.Provider, coverage.Generation, coverage.Sequence, coverage.CapturedAtUtc);
        if (!coverage.IsComplete || coverage.ExpectedTrackIds.Count != observations.Count)
            return Unavailable("交通快照覆盖不完整");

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
            if (!TrafficAttribution.Fresh(sample.UpdatedAtUtc, now) ||
                sample.UpdatedAtUtc > coverage.CapturedAtUtc || sample.UpdatedAtUtc <= lostAt)
                return Unavailable("航迹过期、晚于快照或仍为中断前的数据");
            if (recent.TryGetValue(sample.TrackId, out var previous) &&
                (sample.UpdatedAtUtc < previous.UpdatedAtUtc ||
                 (sample.UpdatedAtUtc == previous.UpdatedAtUtc && sample != previous)))
                return Unavailable("迟到或矛盾的航迹");
            if (sample.GroundSpeedKnots is not double speed || !double.IsFinite(speed) || speed < 0 ||
                !double.IsFinite(sample.TrackDegrees) || sample.TrackDegrees is < 0 or > 360)
                return Unavailable("缺少有效地速或航迹方向");
            if (!double.IsFinite(sample.AltitudeFeet) || sample.VerticalSpeedFpm is not double rate || !double.IsFinite(rate) ||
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
        if (!seen.SetEquals(coverage.ExpectedTrackIds)) return Unavailable("航迹与上游覆盖清单不符");
        // TTL only bounds this additional cross-check; it can never establish completeness.
        if (recent.Keys.Any(id => !seen.Contains(id))) return Unavailable("刚观测到的航迹缺失");
        if (observations.Count < 2) return Unavailable("缺少周边航迹");
        if (ownIndex == -1) return Unavailable("没有本机航迹");
        foreach (var sample in observations) recent[sample.TrackId] = sample;
        verifiedTurns.RemoveMissing(seen);
        var verified = tracks.Select((track, i) => track with
        {
            TurnRateDegreesPerMinute = verifiedTurns.Update(observations[i].TrackId,
                track.TrackDegrees, observations[i].UpdatedAtUtc)
        }).ToArray();
        var own = verified[ownIndex];
        var traffic = verified.Where(t => t != own).ToArray();
        AccAircraftTrack? primary = null;
        CpaResult before = default;
        var uncertain = false;
        CpaResult? crossing = null;
        foreach (var other in traffic)
        {
            if (!detector.TryCalculateCpa(own, other, out var cpa))
                return Unavailable("无法核算全部交通的 CPA");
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
            else if (detector.VerticalOverlap(own, other, cpa) is { } overlap)
                crossing ??= overlap;
            else if (cpa.HorizontalNm <= detector.HorizontalThresholdNm &&
                     !SeparatedVertically(own, other))
                uncertain = true; // A vertical crossing may fall between now and horizontal CPA.
        }

        VerifiedTracks = verified;
        if (primary is null && crossing is { } risk)
            return new(AccResolutionStatus.ManualReview,
                $"人工复核垂直交叉：{risk.TimeMinutes:F1} 分钟后水平 {risk.HorizontalNm:F1} NM，垂直 {risk.VerticalFeet:F0} ft；非许可。",
                now, oldest, own.TrackId);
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
                    if (!detector.TryCalculateCpa(model, other, out var check) || !OutsideEnvelope(model, other, check))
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
