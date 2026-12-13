namespace ATCX.Core.Acc;

public enum AccTrafficSource { OwnAircraft, AiAircraft, MultiplayerAircraft, TrainingTarget }

public sealed record AccRadarTrack(
    string TrackId, string Callsign, GeoPoint Position, double AltitudeFeet,
    double IndicatedAirspeedKnots, double TrackDegrees, AccTrafficSource Source,
    DateTimeOffset UpdatedAtUtc);

/// <summary>Maps the currently available MSFS user-aircraft telemetry into the ACC track model.</summary>
public static class SimConnectAccTrackAdapter
{
    public static AccRadarTrack FromOwnAircraft(
        double latitudeDegrees, double longitudeDegrees, double altitudeFeet,
        double groundSpeedKnots, double trackDegrees, DateTimeOffset receivedAtUtc,
        string callsign = "OWN")
    {
        if (!double.IsFinite(latitudeDegrees) || latitudeDegrees is < -90 or > 90 ||
            !double.IsFinite(longitudeDegrees) || longitudeDegrees is < -180 or > 180)
            throw new ArgumentOutOfRangeException(nameof(latitudeDegrees), "Aircraft coordinates are invalid.");

        return new AccRadarTrack("MSFS-USER-AIRCRAFT", callsign,
            new GeoPoint(latitudeDegrees, longitudeDegrees), altitudeFeet,
            groundSpeedKnots, trackDegrees, AccTrafficSource.OwnAircraft, receivedAtUtc);
    }
}
