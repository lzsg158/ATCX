namespace ATCX.Core.Continuity;

/// <summary>
/// A navigation-database fix snapshot. Coordinates are decimal degrees (WGS84).
/// Region and facility type are optional discriminators; missing discriminators are never
/// treated as proof that two same-named fixes are identical.
/// </summary>
public sealed record RouteFixEvidence(
    string Ident,
    double? Latitude,
    double? Longitude,
    string? Region = null,
    string? FacilityType = null);

public enum FixIdentityStatus { Unavailable, VerifiedSame, Ambiguous, Different }

public sealed record FixIdentityResult(
    FixIdentityStatus Status,
    string NormalizedIdent,
    double? DistanceNm,
    string Reason);

public static class NavigationFixIdentity
{
    public static FixIdentityResult Compare(RouteFixEvidence? left, RouteFixEvidence? right,
        double coordinateToleranceNm = 0.5)
    {
        if (left is null || right is null ||
            string.IsNullOrWhiteSpace(left.Ident) || string.IsNullOrWhiteSpace(right.Ident))
            return new(FixIdentityStatus.Unavailable, "", null, "One or both fix records are unavailable.");

        var a = Normalize(left.Ident);
        var b = Normalize(right.Ident);
        if (!string.Equals(a, b, StringComparison.Ordinal))
            return new(FixIdentityStatus.Different, a, null, "Fix identifiers differ.");

        if (coordinateToleranceNm <= 0 || !double.IsFinite(coordinateToleranceNm))
            throw new ArgumentOutOfRangeException(nameof(coordinateToleranceNm));

        var regionConflict = !string.IsNullOrWhiteSpace(left.Region) &&
            !string.IsNullOrWhiteSpace(right.Region) &&
            !string.Equals(left.Region.Trim(), right.Region.Trim(), StringComparison.OrdinalIgnoreCase);
        var typeConflict = !string.IsNullOrWhiteSpace(left.FacilityType) &&
            !string.IsNullOrWhiteSpace(right.FacilityType) &&
            !string.Equals(left.FacilityType.Trim(), right.FacilityType.Trim(), StringComparison.OrdinalIgnoreCase);
        if (regionConflict || typeConflict)
            return new(FixIdentityStatus.Different, a, null,
                regionConflict ? "Same ident but different region." : "Same ident but different facility type.");

        var leftCoordinates = ValidCoordinates(left.Latitude, left.Longitude);
        var rightCoordinates = ValidCoordinates(right.Latitude, right.Longitude);
        if (leftCoordinates is null || rightCoordinates is null)
            return new(FixIdentityStatus.Ambiguous, a, null,
                "Same ident without two valid coordinate pairs is ambiguous.");

        var distance = GreatCircleNm(leftCoordinates.Value.Lat, leftCoordinates.Value.Lon,
            rightCoordinates.Value.Lat, rightCoordinates.Value.Lon);
        return distance <= coordinateToleranceNm
            ? new(FixIdentityStatus.VerifiedSame, a, distance,
                "Identifier and coordinates agree within tolerance.")
            : new(FixIdentityStatus.Different, a, distance,
                "Same ident but coordinates differ beyond tolerance.");
    }

    private static string Normalize(string value) =>
        new(value.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static (double Lat, double Lon)? ValidCoordinates(double? lat, double? lon)
    {
        if (!lat.HasValue || !lon.HasValue || !double.IsFinite(lat.Value) ||
            !double.IsFinite(lon.Value) || lat < -90 || lat > 90 || lon < -180 || lon > 180)
            return null;
        return (lat.Value, lon.Value);
    }

    private static double GreatCircleNm(double lat1, double lon1, double lat2, double lon2)
    {
        const double earthRadiusNm = 3440.065;
        static double Rad(double degrees) => degrees * Math.PI / 180;
        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var a = Math.Pow(Math.Sin(dLat / 2), 2) +
            Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Pow(Math.Sin(dLon / 2), 2);
        return earthRadiusNm * 2 * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}
