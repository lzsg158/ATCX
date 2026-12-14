using System.Windows.Controls;
using ATCX.Core.Acc;
using ATCX.Core.Traffic;
using ATCX.Desktop;

internal static class ConflictReviewSmoke
{
    public static void Check(RadarWindow radar)
    {
        var review = (TextBlock)radar.FindName("ControlAdvisoryText");
        radar.ConfigureAutomation(new AccSectorDirectory([new("TEST", "Training", "SIM", "TEST",
            AccAltitudeBand.High, 0, 45000, [new(-2, -2), new(-2, 2), new(2, 2), new(2, -2)])]));
        var now = DateTimeOffset.UtcNow;
        var own = SimConnectAccTrackAdapter.FromOwnAircraft(0, 0, 30000, 280, 90, now)
            with { GroundSpeedKnots = 300 };
        var other = SimConnectAccTrackAdapter.FromNearbyAircraft(1, "TEST", 0, 40.0 / 60, 30000, 300, 270, now);
        void CheckPaused()
        {
            if (!review.Text.Contains("暂停") || !review.Text.Contains("人工复核") ||
                review.Text.Contains("CPA") || review.Text.Contains("航迹假设"))
                throw new Exception($"Unverified radar cache offered a review: {review.Text}");
        }

        radar.UpdateOwnAircraft(own);
        radar.UpdateNearbyAircraft([other]);
        CheckPaused();
        if (radar.UpdateTrafficEvidence([new(other.TrackId, other.Callsign,
            AccTrafficSource.AiAircraft, "synthetic", now)]))
            throw new Exception("Display accepted unregistered evidence");
        CheckPaused();

        // Preserve the original positive-identity/no-coverage scenario too.
        var validated = new TrafficPicture(out var registry);
        var adapter = registry.Register("synthetic", AccTrafficSource.AiAircraft, TrafficAccess.Evidence);
        var native = validated.OpenSimConnectSession();
        var stamp = DateTimeOffset.UtcNow;
        native.PublishOwn(own with { UpdatedAtUtc = stamp });
        native.ReplaceNearby(stamp, [new(other with { UpdatedAtUtc = stamp })]);
        if (!validated.TryPublishEvidence(adapter, native.Capture(adapter, other.TrackId),
                new(other.TrackId, other.Callsign, AccTrafficSource.AiAircraft, "synthetic", stamp)))
            throw new Exception("Registered synthetic evidence rejected");
        var confirmed = new RadarWindow(validated);
        confirmed.ConfigureAutomation(new AccSectorDirectory([new("TEST", "Training", "SIM", "TEST",
            AccAltitudeBand.High, 0, 45000, [new(-2, -2), new(-2, 2), new(2, 2), new(2, -2)])]));
        var originalReview = review;
        review = (TextBlock)confirmed.FindName("ControlAdvisoryText");
        CheckPaused(); // identity evidence is not a full-coverage guarantee
        review = originalReview;
        confirmed.Close();
        radar.UpdateNearbyAircraft([other with { UpdatedAtUtc = now.AddSeconds(-10) }]);
        CheckPaused();
        radar.ResetSimulatorTracks();
        CheckPaused();
        radar.UpdateOwnAircraft(own with { UpdatedAtUtc = DateTimeOffset.UtcNow });
        radar.UpdateNearbyAircraft([other with { UpdatedAtUtc = DateTimeOffset.UtcNow }]);
        CheckPaused();
        Console.WriteLine("PASS: uncertified radar coverage remains advisory-free through reconnect (synthetic).");
    }
}
