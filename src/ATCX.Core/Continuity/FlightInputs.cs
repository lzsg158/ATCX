using System.Text.Json;
using System.Text.RegularExpressions;

namespace ATCX.Core.Continuity;

public sealed record FlightIdentity(string Origin, string Destination, string Callsign, string Aircraft);
public enum NavigationMode { Unavailable, Partial, Mismatch, MatchingLabels }
public sealed record NavigationEvidence(string? Origin = null, string? Destination = null,
    string? PlanCycle = null, string? AircraftCycle = null, bool MissingFix = false)
{
    public NavigationRevision? Revision { get; init; }
    // Equality is not evidence of currency, procedure equivalence or permission.
    public NavigationMode Compare(FlightIdentity flight)
    {
        if (MissingFix || Different(Origin, flight.Origin) || Different(Destination, flight.Destination))
            return NavigationMode.Mismatch;
        if (string.IsNullOrWhiteSpace(PlanCycle) && string.IsNullOrWhiteSpace(AircraftCycle))
            return NavigationMode.Unavailable;
        if (!Valid(PlanCycle) || !Valid(AircraftCycle)) return NavigationMode.Partial;
        if (PlanCycle != AircraftCycle) return NavigationMode.Mismatch;
        return string.IsNullOrWhiteSpace(Origin) || string.IsNullOrWhiteSpace(Destination)
            ? NavigationMode.Partial : NavigationMode.MatchingLabels;
    }

    private static bool Different(string? a, string b) =>
        !string.IsNullOrWhiteSpace(a) && !string.Equals(a.Trim(), b, StringComparison.OrdinalIgnoreCase);
    internal static bool Valid(string? cycle) =>
        cycle is not null && Regex.IsMatch(cycle, @"\A[0-9]{2}(0[1-9]|1[0-3])\z");

    // Backward-compatible JSON entry point. XML and legacy OFP callers use FlightPlanCompatibility.
    public static NavigationEvidence FromPlanJson(string json) =>
        FlightPlanCompatibility.Parse(json).Navigation;
}

public enum FlightSource { Simulator, AircraftAdapter }
// Generation is assigned by the connection host on connect and aircraft/scenario reload.
// Family and title are change detectors, never authority or a unique aircraft ID.
public sealed record SimulatorSource(long Generation, string? Family, string? Title, bool LoadEventsAvailable = true)
{
    public bool CanCorrelate => Generation > 0 && LoadEventsAvailable && !string.IsNullOrWhiteSpace(Title);
}

public sealed record FlightSample(DateTimeOffset At, bool OnGround, double AltitudeFeet,
    double VerticalSpeedFpm, double GroundSpeedKnots)
{
    public SimulatorSource? Simulator { get; init; }
    public bool IsUsable(DateTimeOffset now) =>
        At <= now && (now - At).TotalSeconds <= 5 &&
        AltitudeFeet is >= -2000 and <= 100000 && Math.Abs(VerticalSpeedFpm) <= 20000 &&
        GroundSpeedKnots is >= 0 and <= 1500;
}

public enum TrackingMode { Simulator, AircraftAdapter, PilotReports, Conflicting }
public sealed record FlightObservation(TrackingMode Mode, FlightSample? Sample)
{
    // Source-specific generation plus an opaque per-mailbox stream binding.
    // A→B→A can reuse the same sample object but not the same binding.
    internal object? Binding { get; init; }
    public long SourceRevision { get; init; }
    // A movement between two controller polls invalidates a previously observed stop.
    internal DateTimeOffset? LastGroundMotion { get; init; }
}

/// <summary>Thread-safe latest-sample mailbox. Independent telemetry producers may publish concurrently.</summary>
public sealed class FlightInputs
{
    private readonly object gate = new();
    private readonly Dictionary<FlightSource, FlightSample> recent = new();
    private readonly HashSet<FlightSource> disputed = new();

    private object binding = new();
    private object? adapterStream;
    private long adapterRevision, simulatorRevision;
    private DateTimeOffset? simulatorWithdrawal;
    private long lastGeneration;
    private DateTimeOffset? lastGroundMotion;

    private void RotateSimulator()
    {
        simulatorRevision++;
        lastGroundMotion = null;
        binding = new();
    }

    private void ExpireSimulator(DateTimeOffset now)
    {
        if (recent.TryGetValue(FlightSource.Simulator, out var previous) &&
            (now - previous.At).TotalSeconds > 5)
        {
            simulatorWithdrawal = previous.At.AddSeconds(5);
            recent.Remove(FlightSource.Simulator);
            disputed.Remove(FlightSource.Simulator);
            RotateSimulator();
        }
    }

    // A separate view keeps the host's navigation cache tied to primary telemetry
    // even while a healthy backup is selected or the two sources disagree.
    public (long Revision, FlightSample? Sample) SimulatorState(DateTimeOffset now)
    {
        lock (gate)
        {
            ExpireSimulator(now);
            return (simulatorRevision, !disputed.Contains(FlightSource.Simulator) &&
                recent.TryGetValue(FlightSource.Simulator, out var sample) && sample.IsUsable(now) ? sample : null);
        }
    }

    // Each reconnect has its own monotonic timestamp stream.
    internal void PublishAdapter(object? stream, FlightSample? value, DateTimeOffset now)
    {
        lock (gate) PublishCore(FlightSource.AircraftAdapter, value, now, stream);
    }

    public void Publish(FlightSource source, FlightSample? value, DateTimeOffset now)
    {
        lock (gate) PublishCore(source, value, now, this);
    }

    private void PublishCore(FlightSource source, FlightSample? value, DateTimeOffset now, object? stream)
    {
        if (value is not null && !value.IsUsable(now)) return;
        if (source == FlightSource.Simulator)
        {
            // A disconnect and reconnect can both arrive between two cockpit ticks.
            // Do not let three-frame evidence straddle that break or accept a
            // delayed sample originating before the simulator was withdrawn.
            if (now < simulatorWithdrawal || value?.At < simulatorWithdrawal) return;
            if (value is null)
            {
                if (recent.TryGetValue(source, out var previous) && previous.At > now) return;
                simulatorWithdrawal = now;
                disputed.Remove(source);
                recent.Remove(source);
                RotateSimulator();
                return;
            }
            if (value.Simulator is { } identity && identity.Generation < lastGeneration) return;
            if (recent.TryGetValue(source, out var prior) && value.At < prior.At) return;
            ExpireSimulator(now);
            if (value.At < simulatorWithdrawal) return;
            if (value.Simulator is { } incoming) lastGeneration = incoming.Generation;
            if (!recent.TryGetValue(source, out prior))
                RotateSimulator();
            else if (value.At > prior.At && (prior.Simulator != value.Simulator ||
                     value.Simulator is { CanCorrelate: false } || disputed.Contains(source)))
                RotateSimulator();
            // Equal timestamps fall through to the original dispute check, including
            // identical measurements carrying conflicting source metadata.
        }
        if (source == FlightSource.AircraftAdapter)
        {
            var next = value is null ? null : stream;
            if (!ReferenceEquals(adapterStream, next))
            {
                adapterStream = next;
                adapterRevision++;
                binding = new();
                disputed.Remove(source);
                recent.Remove(source);
            }
        }
        if (value is null) recent.Remove(source);
        else if (!recent.TryGetValue(source, out var last) || last.At < value.At)
        {
            disputed.Remove(source);
            recent[source] = value;
            if (source == FlightSource.Simulator)
            {
                if (!value.OnGround) lastGroundMotion = null;
                else if (value.GroundSpeedKnots > 1) lastGroundMotion = value.At;
            }
        }
        else if (last.At == value.At && last != value && disputed.Add(source))
        {
            // Do not resolve contradictory same-time frames by arrival order.
            binding = new();
            if (source == FlightSource.Simulator) simulatorRevision++;
            else adapterRevision++;
        }
    }

    public FlightObservation Observe(DateTimeOffset now) => Read(now, expire: true);

    // Diagnostic polling must never rotate or withdraw the live flight binding.
    internal FlightObservation Peek(DateTimeOffset now) => Read(now, expire: false);

    private FlightObservation Read(DateTimeOffset now, bool expire)
    {
        lock (gate)
        {
            if (expire) ExpireSimulator(now);
            FlightSample? Latest(FlightSource source) =>
                recent.TryGetValue(source, out var sample) && sample.IsUsable(now) ? sample : null;
            var primary = Latest(FlightSource.Simulator);
            var backup = Latest(FlightSource.AircraftAdapter);
            if ((primary is not null && disputed.Contains(FlightSource.Simulator)) ||
                (backup is not null && disputed.Contains(FlightSource.AircraftAdapter)))
                return new(TrackingMode.Conflicting, null);
            if (primary is not null && backup is not null &&
                (primary.OnGround != backup.OnGround || Math.Abs(primary.AltitudeFeet - backup.AltitudeFeet) > 500 ||
                 (Math.Sign(primary.VerticalSpeedFpm) != Math.Sign(backup.VerticalSpeedFpm) &&
                  Math.Min(Math.Abs(primary.VerticalSpeedFpm), Math.Abs(backup.VerticalSpeedFpm)) > 300)))
                return new(TrackingMode.Conflicting, null);
            if (primary is not null) return new(TrackingMode.Simulator, primary)
                { SourceRevision = simulatorRevision, Binding = binding, LastGroundMotion = lastGroundMotion };
            if (backup is not null) return new(TrackingMode.AircraftAdapter, backup) { SourceRevision = adapterRevision, Binding = binding };
            return new(TrackingMode.PilotReports, null);
        }
    }
}
