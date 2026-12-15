using ATCX.Core.Traffic;

namespace ATCX.Core.Continuity;

/// <summary>Desktop integration quarantine, not a Traffic Pro implementation.
/// Until external object binding is generation-attested, a separate cooperative
/// or test source can remain visible but must not label a native SimConnect row.
/// </summary>
public static class JointTrafficIntake
{
    public static IReadOnlyList<TrafficSample> IsolateExternalRows(IReadOnlyList<TrafficSample> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return Array.AsReadOnly(rows.Select(row => row with { LinkedSimObjectId = null, Binding = null }).ToArray());
    }
}
