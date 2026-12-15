using System.Runtime.InteropServices;

namespace ATCX.SimConnect.Windows;

/// <summary>
/// Local MSFS user-aircraft measurements from a single, separate packet. The UTC
/// times bound delivery, not simulator time or a fabricated primary-frame timestamp.
/// Ambient pressure is not QNH; local wind is not a route forecast or a clearance.
/// </summary>
public sealed record LocalAtmosphere(long Generation, DateTimeOffset RequestedUtc, DateTimeOffset ReceivedUtc,
    double Latitude, double Longitude, double AltitudeFeet, double PressureInHg,
    double TemperatureCelsius, double WindDegreesTrue, double WindKnots)
{
    public bool Fresh(long generation, DateTimeOffset now) => Generation > 0 && Generation == generation &&
        RequestedUtc <= ReceivedUtc && ReceivedUtc <= now && now - RequestedUtc <= TimeSpan.FromSeconds(3);
}

public sealed partial class SimConnectNativeClient
{
    // MSFS 2024 SDK: Miscellaneous Variables / Ambient-Weather, FLOAT64.
    // Optional definition: never extend the required primary-telemetry layout.
    private const uint AtmosphereDefinition = 8, PeriodOnce = 1;
    private static readonly (string Name, string Units)[] AtmosphereFields =
    [
        ("PLANE LATITUDE", "degrees"), ("PLANE LONGITUDE", "degrees"), ("PLANE ALTITUDE", "feet"),
        ("AMBIENT PRESSURE", "inHg"), ("AMBIENT TEMPERATURE", "celsius"),
        ("AMBIENT WIND DIRECTION", "degrees"), ("AMBIENT WIND VELOCITY", "knots")
    ];

    private sealed record AtmosphereRequest(uint Id, long Generation, DateTimeOffset RequestedUtc);
    private AtmosphereRequest? pendingAtmosphere;
    private volatile LocalAtmosphere? atmosphere;
    private bool atmosphereAvailable;
    // Distinct from periodic IDs (low nibble 1..7), facilities (0x7...) and sweeps.
    private uint nextAtmosphereId = 0x60000008;
    private DateTimeOffset? atmospherePrimary;

    public LocalAtmosphere? ReadLocalAtmosphere()
    {
        var sample = atmosphere;
        return connected && sample?.Fresh(Generation, DateTimeOffset.UtcNow) == true ? sample : null;
    }

    private void ClearAtmosphere()
    {
        atmosphere = null;
        pendingAtmosphere = null;
        atmospherePrimary = null;
    }

    private void RegisterAtmosphere(IntPtr handle)
    {
        for (uint i = 0; i < AtmosphereFields.Length; i++)
        {
            var (name, units) = AtmosphereFields[i];
            Marshal.ThrowExceptionForHR(native.SimConnect_AddToDataDefinition(
                handle, AtmosphereDefinition, name, units, Float64, 0, i));
        }
    }

    // One outstanding request. Never re-use an ID after a timeout, aircraft
    // reload or scenario change. Unsupported fields cannot stop the ATC loop.
    private void PumpAtmosphere(IntPtr handle)
    {
        if (!atmosphereAvailable || renewing || !loadEvents || title is null ||
            lastPrimary is not { } primary || atmospherePrimary == primary) return;
        var now = DateTimeOffset.UtcNow;
        if (pendingAtmosphere is { } pending && (now - pending.RequestedUtc).TotalSeconds is >= 0 and <= 2)
            return;
        if (nextAtmosphereId >= 0x70000000 || (now - primary).TotalSeconds is < 0 or > 2 ||
            (now - titleAt).TotalSeconds is < 0 or > 5) return;
        atmospherePrimary = primary;
        var request = new AtmosphereRequest(nextAtmosphereId, Generation, now);
        nextAtmosphereId += 16;
        pendingAtmosphere = request;
        atmosphereAvailable = TryOptional(() => Marshal.ThrowExceptionForHR(
            native.SimConnect_RequestDataOnSimObject(handle, request.Id, AtmosphereDefinition,
                UserObjectId, PeriodOnce, 0, 0, 0, 0)), "Local atmosphere");
        if (!atmosphereAvailable) ClearAtmosphere();
    }

    private void ReceiveAtmosphere(IntPtr data, uint size, uint requestId)
    {
        if (pendingAtmosphere is not { } request || request.Id != requestId) return;
        pendingAtmosphere = null;
        atmosphere = null;
        var now = DateTimeOffset.UtcNow;
        if (renewing || title is null || request.Generation != Generation ||
            (now - request.RequestedUtc).TotalSeconds is < 0 or > 2 ||
            size != SimObjectDataOffset + AtmosphereFields.Length * sizeof(double) ||
            Marshal.ReadInt32(data, 0) != size || Marshal.ReadInt32(data, 16) != UserObjectId ||
            Marshal.ReadInt32(data, 20) != AtmosphereDefinition || Marshal.ReadInt32(data, 24) != 0 ||
            Marshal.ReadInt32(data, 36) != AtmosphereFields.Length) return;
        var values = new double[AtmosphereFields.Length];
        Marshal.Copy(IntPtr.Add(data, SimObjectDataOffset), values, 0, values.Length);
        atmosphere = DecodeAtmosphere(request.Generation, request.RequestedUtc, now, values);
    }

    internal static LocalAtmosphere? DecodeAtmosphere(long generation, DateTimeOffset requested,
        DateTimeOffset received, double[] fields)
    {
        if (generation <= 0 || (received - requested).TotalSeconds is < 0 or > 2 ||
            fields.Length != AtmosphereFields.Length || !fields.All(double.IsFinite) ||
            fields[0] is < -90 or > 90 || fields[1] is < -180 or > 180 ||
            fields[2] is < -2000 or > 100000 || fields[3] is <= 0 or > 40 ||
            fields[4] is < -150 or > 80 || fields[5] is < 0 or > 360 || fields[6] is < 0 or > 400)
            return null;
        return new(generation, requested, received, fields[0], fields[1], fields[2], fields[3],
            fields[4], fields[5], fields[6]);
    }
}
