namespace ATCX.Core.Acc;

/// <summary>Per-track smoothed heading-rate estimator with wraparound and timestamp/outlier guards.</summary>
public sealed class AccTurnRateEstimator
{
    private sealed record Sample(double HeadingDegrees, DateTimeOffset TimestampUtc, double SmoothedRate);
    private readonly Dictionary<string, Sample> samples = new(StringComparer.OrdinalIgnoreCase);
    private readonly double smoothingFactor;
    private readonly double maximumRateDegreesPerMinute;
    private readonly TimeSpan maximumSampleGap;

    public AccTurnRateEstimator(double smoothingFactor = 0.35, double maximumRateDegreesPerMinute = 360, TimeSpan? maximumSampleGap = null)
    {
        if (!double.IsFinite(smoothingFactor) || smoothingFactor is <= 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(smoothingFactor));
        if (!double.IsFinite(maximumRateDegreesPerMinute) || maximumRateDegreesPerMinute <= 0 || maximumRateDegreesPerMinute > 720)
            throw new ArgumentOutOfRangeException(nameof(maximumRateDegreesPerMinute));
        this.smoothingFactor = smoothingFactor;
        this.maximumRateDegreesPerMinute = maximumRateDegreesPerMinute;
        this.maximumSampleGap = maximumSampleGap ?? TimeSpan.FromMinutes(1);
        if (this.maximumSampleGap <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(maximumSampleGap));
    }

    public double Update(string trackId, double headingDegrees, DateTimeOffset timestampUtc)
    {
        if (string.IsNullOrWhiteSpace(trackId)) throw new ArgumentException("Track ID is required.", nameof(trackId));
        if (!double.IsFinite(headingDegrees) || headingDegrees is < 0 or >= 360)
            throw new ArgumentOutOfRangeException(nameof(headingDegrees));
        timestampUtc = timestampUtc.ToUniversalTime();
        if (!samples.TryGetValue(trackId, out var previous))
        {
            samples[trackId] = new Sample(headingDegrees, timestampUtc, 0);
            return 0;
        }
        var elapsed = timestampUtc - previous.TimestampUtc;
        if (elapsed <= TimeSpan.Zero) return previous.SmoothedRate;
        if (elapsed > maximumSampleGap)
        {
            samples[trackId] = new Sample(headingDegrees, timestampUtc, 0);
            return 0;
        }

        var delta = ((headingDegrees - previous.HeadingDegrees + 540) % 360) - 180;
        var rawRate = delta / elapsed.TotalMinutes;
        if (!double.IsFinite(rawRate) || Math.Abs(rawRate) > maximumRateDegreesPerMinute)
        {
            samples[trackId] = new Sample(headingDegrees, timestampUtc, 0);
            return 0;
        }

        var smoothed = previous.SmoothedRate * (1 - smoothingFactor) + rawRate * smoothingFactor;
        samples[trackId] = new Sample(headingDegrees, timestampUtc, smoothed);
        return smoothed;
    }

    public void RemoveMissing(ISet<string> activeTrackIds)
    {
        ArgumentNullException.ThrowIfNull(activeTrackIds);
        foreach (var id in samples.Keys.Where(x => !activeTrackIds.Contains(x)).ToArray())
            samples.Remove(id);
    }
}
