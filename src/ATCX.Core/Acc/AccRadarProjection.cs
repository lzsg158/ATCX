namespace ATCX.Core.Acc;

/// <summary>Local nautical-mile projection for a radar scope centered on a reference position.</summary>
public sealed class AccRadarProjection
{
    private const double EarthRadiusNm = 3440.065;
    private readonly GeoPoint center;
    private readonly double centerLatitudeRadians;

    public AccRadarProjection(GeoPoint center)
    {
        ArgumentNullException.ThrowIfNull(center);
        if (!double.IsFinite(center.Latitude) || center.Latitude is < -90 or > 90 ||
            !double.IsFinite(center.Longitude) || center.Longitude is < -180 or > 180)
            throw new ArgumentOutOfRangeException(nameof(center));
        this.center = center;
        centerLatitudeRadians = center.Latitude * Math.PI / 180;
    }

    public (double EastNm, double NorthNm) Project(GeoPoint point)
    {
        ArgumentNullException.ThrowIfNull(point);
        if (!double.IsFinite(point.Latitude) || point.Latitude is < -90 or > 90 ||
            !double.IsFinite(point.Longitude) || point.Longitude is < -180 or > 180)
            throw new ArgumentOutOfRangeException(nameof(point));

        var latitude = point.Latitude * Math.PI / 180;
        var deltaLongitude = NormalizeLongitude(point.Longitude - center.Longitude) * Math.PI / 180;
        var deltaLatitude = latitude - centerLatitudeRadians;
        var meanLatitude = (latitude + centerLatitudeRadians) / 2;
        var east = EarthRadiusNm * deltaLongitude * Math.Cos(meanLatitude);
        var north = EarthRadiusNm * deltaLatitude;
        return (east, north);
    }

    public static double NormalizeLongitude(double degrees)
    {
        var normalized = (degrees + 540) % 360 - 180;
        return normalized == -180 && degrees > 0 ? 180 : normalized;
    }
}
