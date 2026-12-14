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
        radar.UpdateOwnAircraft(own);
        radar.UpdateNearbyAircraft([other]);
        if (!review.Text.Contains("非许可") || !review.Text.Contains("CPA"))
            throw new Exception($"Missing model review: {review.Text}");
        radar.UpdateNearbyAircraft([other with { UpdatedAtUtc = now.AddSeconds(-10) }]);
        if (!review.Text.Contains("暂停") || review.Text.Contains("CPA"))
            throw new Exception($"Stale review: {review.Text}");
        radar.UpdateNearbyAircraft([other with { UpdatedAtUtc = DateTimeOffset.UtcNow }]);
        if (!review.Text.Contains("CPA")) throw new Exception($"Review not restored: {review.Text}");
        radar.ResetSimulatorTracks();
        if (!review.Text.Contains("暂停")) throw new Exception("Review survived disconnection");
        Console.WriteLine("PASS: radar conflict review, stale data, recovery and disconnect (synthetic).");
    }
}
