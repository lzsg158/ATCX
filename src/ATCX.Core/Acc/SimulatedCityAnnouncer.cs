using ATCX.Core.Continuity;
using ATCX.Core.Domain;

namespace ATCX.Core.Acc;

/// <summary>Training advisory only. Channel remains an opaque SIM identifier, never a radio command.</summary>
public sealed record SimulatedCityCall(string CityId, string Name, string Channel, string Text, string Spoken);

/// <summary>One serialized simulator flight. Interpolated history never supplies an active city or clearance.</summary>
public sealed class SimulatedCityAnnouncer
{
    private readonly SimulatedCityBoundaryIndex boundaries;
    private readonly string callsign;
    private long generation, revision, seat = -1;
    private object? binding;
    private DateTimeOffset? last;
    private string? candidate, announced;
    private (double Latitude, double Longitude) position;

    private FlightSample? previousFix;

    // Per observation, not a replay queue. Read immediately after Observe, including a null call.
    public IReadOnlyList<SimulatedCityTransit> Transits { get; private set; } = [];
    public bool SegmentUnverified { get; private set; }
    public SimulatedCityCall? Current { get; private set; }

    public SimulatedCityAnnouncer(SimulatedCityBoundaryIndex boundaries, string callsign)
    {
        ArgumentNullException.ThrowIfNull(boundaries);
        if (string.IsNullOrEmpty(callsign) || callsign.Length is < 2 or > 10 ||
            !callsign.All(char.IsAsciiLetterOrDigit)) throw new ArgumentException("Invalid flight callsign.", nameof(callsign));
        this.boundaries = boundaries;
        this.callsign = callsign.ToUpperInvariant();
    }

    // Keep the last announced ID and monotonic watermarks across a dropout.
    public void Suspend()
    {
        Current = null;
        candidate = null;
        previousFix = null;
        Transits = [];
        SegmentUnverified = false;
    }

    public SimulatedCityCall? Observe(FlightObservation observation, FlightSample? sample,
        double latitude, double longitude, FlightPhase phase, ControllerPosition owner, long seatId,
        bool suspended, DateTimeOffset now)
    {
        Transits = [];
        SegmentUnverified = false;
        if (observation is not { Mode: TrackingMode.Simulator, Binding: not null, SourceRevision: > 0 } ||
            sample is not { Simulator.CanCorrelate: true } || !ReferenceEquals(sample, observation.Sample) ||
            !sample.IsUsable(now) || now - sample.At > TimeSpan.FromSeconds(3) ||
            sample.Simulator.Generation < generation || observation.SourceRevision < revision ||
            seatId < 0 || seatId < seat || sample.At < last)
        {
            Suspend();
            return null;
        }

        var changed = generation != sample.Simulator.Generation || revision != observation.SourceRevision ||
            !ReferenceEquals(binding, observation.Binding) || seat != seatId;
        generation = sample.Simulator.Generation;
        revision = observation.SourceRevision;
        binding = observation.Binding;
        seat = seatId;
        if (changed || sample.At - last > TimeSpan.FromSeconds(3)) Suspend();
        var duplicate = sample.At == last;
        last = sample.At;

        if (suspended || sample.OnGround || owner != ControllerPosition.Center ||
            phase is not (FlightPhase.Climb or FlightPhase.Cruise or FlightPhase.Descent) ||
            sample.At < boundaries.EffectiveUtc || boundaries.Resolve(latitude, longitude, now) is not { } city)
        {
            Suspend();
            return null;
        }

        if (duplicate)
        {
            if (position != (latitude, longitude)) Suspend();
            return null;
        }
        if (previousFix is { } prior)
        {
            var path = now - prior.At <= TimeSpan.FromSeconds(3)
                ? boundaries.Trace(position, prior, (latitude, longitude), sample) : null;
            SegmentUnverified = path is null;
            Transits = path ?? [];
        }
        previousFix = sample;
        position = (latitude, longitude);
        // Two distinct, contiguous fixes avoid triggering on a single GPS/border excursion.
        if (candidate != city.Id)
        {
            candidate = city.Id;
            Current = null;
            return null;
        }
        if (Current is not null) return null;
        var name = city.Name.EndsWith('市') ? city.Name[..^1] : city.Name;
        var channel = city.Channels[0]; // Stable position 01, not a real frequency.
        var label = channel["SIM-".Length..];
        var digits = string.Concat(label.Select(c => c == '.' ? '点' : "洞幺两三四五六拐八九"[c - '0']));
        var prefix = $"{callsign}，请联系{name}区调，频率";
        Current = new(city.Id, name, channel, prefix + label + "。", prefix + digits + "。");
        if (announced == city.Id) return null;
        announced = city.Id;
        return Current;
    }
}
