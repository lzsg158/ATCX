namespace ATCX.Core.Acc;

public enum AccTrafficSource { OwnAircraft, AiAircraft, MultiplayerAircraft, TrainingTarget, UnclassifiedAircraft }

/// <summary>A missing vertical rate is not evidence of level flight. Supply zero explicitly when measured.</summary>
public sealed record AccRadarTrack(
    string TrackId, string Callsign, GeoPoint Position, double AltitudeFeet,
    double IndicatedAirspeedKnots, double TrackDegrees, AccTrafficSource Source,
    DateTimeOffset UpdatedAtUtc,
    double? GroundSpeedKnots = null,
    double? VerticalSpeedFpm = null);

/// <summary>Maps the currently available MSFS user-aircraft telemetry into the ACC track model.</summary>
public static class SimConnectAccTrackAdapter
{
    public static AccRadarTrack FromOwnAircraft(
        double latitudeDegrees, double longitudeDegrees, double altitudeFeet,
        double indicatedAirspeedKnots, double trackDegrees, DateTimeOffset receivedAtUtc,
        string callsign = "OWN", double? verticalSpeedFpm = null)
    {
        if (!double.IsFinite(latitudeDegrees) || latitudeDegrees is < -90 or > 90 ||
            !double.IsFinite(longitudeDegrees) || longitudeDegrees is < -180 or > 180)
            throw new ArgumentOutOfRangeException(nameof(latitudeDegrees), "Aircraft coordinates are invalid.");

        return new AccRadarTrack("MSFS-USER-AIRCRAFT", callsign,
            new GeoPoint(latitudeDegrees, longitudeDegrees), altitudeFeet,
            indicatedAirspeedKnots, trackDegrees, AccTrafficSource.OwnAircraft, receivedAtUtc,
            VerticalSpeedFpm: verticalSpeedFpm);
    }
    // A nearby SimConnect object is not sufficient evidence of AI or player origin.
    public static AccRadarTrack FromNearbyAircraft(
        uint objectId, string callsign, double latitudeDegrees, double longitudeDegrees,
        double altitudeFeet, double groundSpeedKnots, double trackDegrees, DateTimeOffset receivedAtUtc,
        double? verticalSpeedFpm = null)
    {
        var label = callsign == $"AI-{objectId}" ? $"OBJ-{objectId}" : callsign;
        return FromAiAircraft($"SIM-{objectId}", label, latitudeDegrees, longitudeDegrees,
            altitudeFeet, groundSpeedKnots, trackDegrees, receivedAtUtc, verticalSpeedFpm)
            with { Source = AccTrafficSource.UnclassifiedAircraft };
    }

    public static AccRadarTrack FromAiAircraft(
        string trackId, string callsign, double latitudeDegrees, double longitudeDegrees,
        double altitudeFeet, double groundSpeedKnots, double trackDegrees, DateTimeOffset receivedAtUtc,
        double? verticalSpeedFpm = null)
    {
        if (string.IsNullOrWhiteSpace(trackId)) throw new ArgumentException("Track ID is required.", nameof(trackId));
        if (string.IsNullOrWhiteSpace(callsign)) throw new ArgumentException("Callsign is required.", nameof(callsign));
        if (!double.IsFinite(latitudeDegrees) || latitudeDegrees is < -90 or > 90 ||
            !double.IsFinite(longitudeDegrees) || longitudeDegrees is < -180 or > 180)
            throw new ArgumentOutOfRangeException(nameof(latitudeDegrees), "Aircraft coordinates are invalid.");
        if (!double.IsFinite(altitudeFeet) || !double.IsFinite(groundSpeedKnots) ||
            !double.IsFinite(trackDegrees) || trackDegrees is < 0 or >= 360 ||
            (verticalSpeedFpm is double rate && !double.IsFinite(rate)))
            throw new ArgumentOutOfRangeException(nameof(altitudeFeet), "Aircraft telemetry is invalid.");

        return new AccRadarTrack(trackId, callsign.Trim(),
            new GeoPoint(latitudeDegrees, longitudeDegrees), altitudeFeet,
            0, trackDegrees, AccTrafficSource.AiAircraft, receivedAtUtc, groundSpeedKnots, verticalSpeedFpm);
    }

}
