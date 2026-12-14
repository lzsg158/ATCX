using System.Net;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Text.Json;

namespace ATCX.Speech.VoicePro;

public enum VoiceStage { Capture, Recognition, Synthesis, Playback, Session, Delivery }
public enum VoiceFault { None, Timeout, Cancelled, Disconnected, Authentication, Device, InvalidData, Service, Unknown }
public enum VoiceHealth { Unknown, Healthy, Degraded, Unavailable }

public sealed record VoiceDiagnosticEvent(
    long Sequence, long Generation, VoiceStage Stage, TimeSpan Elapsed, VoiceFault Fault);

public sealed record VoiceStageStatistics(
    VoiceStage Stage, int Successes, int Failures, int Timeouts, int Cancellations,
    double? MeanMs, double? P50Ms, double? P95Ms, double? P99Ms, VoiceFault? LastOutcome);

public sealed record VoiceDiagnosticSnapshot(
    long Generation, VoiceHealth Health, long Dropped, long Stale,
    IReadOnlyList<VoiceDiagnosticEvent> Events, IReadOnlyList<VoiceStageStatistics> Stages);

/// <summary>
/// Bounded, process-local telemetry. No message, exception, identity, audio or arbitrary tags.
/// One instance per logical radio; generations must increase on reconnect. Elapsed is measured
/// by the caller using a monotonic clock, not a provider's timestamp.
/// </summary>
public sealed class VoiceDiagnostics
{
    private readonly object _gate = new();
    private readonly Queue<VoiceDiagnosticEvent> _events;
    private readonly Dictionary<VoiceStage, VoiceFault> _outcomes = new();
    private readonly int _capacity;
    private long _generation, _sequence, _dropped, _stale;

    public VoiceDiagnostics(int capacity = 256)
    {
        if (capacity is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
        _events = new(capacity);
    }

    public void Record(long generation, VoiceStage stage, TimeSpan elapsed, VoiceFault fault = VoiceFault.None)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        if (!Enum.IsDefined(stage)) throw new ArgumentOutOfRangeException(nameof(stage));
        if (!Enum.IsDefined(fault)) throw new ArgumentOutOfRangeException(nameof(fault));
        if (elapsed < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(elapsed));
        lock (_gate)
        {
            if (generation < _generation)
            {
                _stale++;
                return;
            }
            if (generation > _generation)
            {
                _generation = generation;
                _outcomes.Clear();
            }
            if (_events.Count >= _capacity)
            {
                _events.Dequeue();
                _dropped++;
            }
            _events.Enqueue(new(++_sequence, generation, stage, elapsed, fault));
            // Stopping ordinary playback for an emergency is not a service failure or a repair.
            if (fault != VoiceFault.Cancelled) _outcomes[stage] = fault;
        }
    }

    public VoiceDiagnosticSnapshot Snapshot()
    {
        long generation, dropped, stale;
        VoiceDiagnosticEvent[] events;
        Dictionary<VoiceStage, VoiceFault> outcomes;
        lock (_gate)
        {
            (generation, dropped, stale) = (_generation, _dropped, _stale);
            events = _events.ToArray();
            outcomes = new(_outcomes);
        }
        // Percentiles use successful observations in the retained current-generation window.
        // Outstanding faults survive unrelated high-frequency capture events and log eviction.
        var stages = Enum.GetValues<VoiceStage>().Select(stage =>
        {
            var samples = events.Where(e => e.Generation == generation && e.Stage == stage).ToArray();
            var ms = samples.Where(e => e.Fault == VoiceFault.None)
                .Select(e => e.Elapsed.TotalMilliseconds).Order().ToArray();
            double? Percentile(int p) => ms.Length == 0 ? null : ms[(ms.Length * p + 99) / 100 - 1];
            int Count(VoiceFault fault) => samples.Count(e => e.Fault == fault);
            return new VoiceStageStatistics(stage, ms.Length,
                samples.Length - ms.Length - Count(VoiceFault.Cancelled),
                Count(VoiceFault.Timeout), Count(VoiceFault.Cancelled),
                ms.Length == 0 ? null : ms.Average(), Percentile(50), Percentile(95), Percentile(99),
                outcomes.TryGetValue(stage, out var last) ? last : null);
        }).ToArray();
        var health = outcomes.Values.Any(f => f is VoiceFault.Authentication or VoiceFault.Device or VoiceFault.Disconnected)
            ? VoiceHealth.Unavailable
            : outcomes.Values.Any(f => f != VoiceFault.None) ? VoiceHealth.Degraded
            : new[] { VoiceStage.Capture, VoiceStage.Recognition, VoiceStage.Synthesis, VoiceStage.Playback }
                .All(outcomes.ContainsKey) ? VoiceHealth.Healthy : VoiceHealth.Unknown;
        return new(generation, health, dropped, stale, Array.AsReadOnly(events), Array.AsReadOnly(stages));
    }

    // Never inspect or retain exception text: provider messages may contain user data or headers.
    public static VoiceFault Classify(Exception exception) => exception switch
    {
        TimeoutException or OperationCanceledException { InnerException: TimeoutException } => VoiceFault.Timeout,
        OperationCanceledException => VoiceFault.Cancelled,
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
            or AuthenticationException or UnauthorizedAccessException => VoiceFault.Authentication,
        InvalidDataException or JsonException or FormatException => VoiceFault.InvalidData,
        WebSocketException or EndOfStreamException or HttpRequestException { StatusCode: null }
            or System.Net.Sockets.SocketException => VoiceFault.Disconnected,
        HttpRequestException { StatusCode: HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout } => VoiceFault.Timeout,
        HttpRequestException or InvalidOperationException => VoiceFault.Service,
        IOException or System.Runtime.InteropServices.ExternalException => VoiceFault.Device,
        _ => VoiceFault.Unknown
    };
}
