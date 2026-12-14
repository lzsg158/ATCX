using System.Windows.Controls;
using ATCX.Core.Acc;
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
        radar.UpdateTrafficEvidence([new(other.TrackId, other.Callsign,
            AccTrafficSource.AiAircraft, "synthetic", now)]);
        CheckPaused(); // identity evidence is not a full-coverage guarantee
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
