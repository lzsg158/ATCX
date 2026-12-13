namespace ATCX.Core.Acc;

public enum AccTrafficSource { OwnAircraft, AiAircraft, MultiplayerAircraft, TrainingTarget }

public sealed record AccRadarTrack(
    string TrackId, string Callsign, GeoPoint Position, double AltitudeFeet,
    double GroundSpeedKnots, double TrackDegrees, AccTrafficSource Source,
    DateTimeOffset UpdatedAtUtc);

/// <summary>Maps the currently available MSFS user-aircraft telemetry into the ACC track model.</summary>
public static class SimConnectAccTrackAdapter
{
    public static AccRadarTrack FromOwnAircraft(
        ATCX.SimConnect.Windows.SimConnectNativeClient.SimConnectTelemetrySnapshot telemetry,
        string callsign = "OWN")
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        if (!double.IsFinite(telemetry.LatitudeDegrees) || telemetry.LatitudeDegrees is < -90 or > 90 ||
            !double.IsFinite(telemetry.LongitudeDegrees) || telemetry.LongitudeDegrees is < -180 or > 180)
            throw new ArgumentOutOfRangeException(nameof(telemetry), "SimConnect returned invalid aircraft coordinates.");

        return new AccRadarTrack("MSFS-USER-AIRCRAFT", callsign,
            new GeoPoint(telemetry.LatitudeDegrees, telemetry.LongitudeDegrees),
            telemetry.AltitudeFeet, telemetry.IndicatedAirspeedKnots,
            telemetry.TrueHeadingDegrees, AccTrafficSource.OwnAircraft, telemetry.ReceivedAtUtc);
    }
}
