using System.Globalization;

namespace ATCX.Core.Acc;

/// <summary>
/// Internal channel labels only. These are not MHz, simulator COM frequencies, or
/// evidence of an ATC sector. Use persisted slots, never a row's display index.
/// </summary>
public static class SimulatedChannelAllocator
{
    public const int MaxCitySlot = 1_599;
    public const int MaxAirportSlot = 26_665;

    /// <summary>Returns synthetic city positions 01, 02, 03 in that order.</summary>
    public static IReadOnlyList<string> City(int slot)
    {
        if (slot is < 0 or > MaxCitySlot)
            throw new ArgumentOutOfRangeException(nameof(slot));

        return Block(160_000 + slot * 25, 3);
    }

    /// <summary>Returns synthetic airport positions DEL, GND, TWR, DEP, APP in that order.</summary>
    public static IReadOnlyList<string> Airport(int slot)
    {
        if (slot is < 0 or > MaxAirportSlot)
            throw new ArgumentOutOfRangeException(nameof(slot));

        return Block(200_000 + slot * 30, 5);
    }

    // Integer units and invariant formatting avoid floating-point drift and locale-dependent labels.
    private static IReadOnlyList<string> Block(int start, int count)
    {
        var labels = new string[count];
        for (var i = 0; i < count; i++)
        {
            var code = start + i * 5;
            labels[i] = string.Create(CultureInfo.InvariantCulture, $"SIM-{code / 1000:000}.{code % 1000:000}");
        }

        return Array.AsReadOnly(labels);
    }
}
