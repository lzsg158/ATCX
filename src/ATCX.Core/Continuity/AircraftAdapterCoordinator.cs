using System.Runtime.CompilerServices;

namespace ATCX.Core.Continuity;

/// <summary>
/// Aircraft-specific adapters translate FMS/SDK/vendor data into ATCX normalized units:
/// feet, feet/minute, knots, UTC/offset-aware sample time, and explicit on-ground state.
/// Adapters are read-only; they cannot issue simulator events or ATC clearances.
/// </summary>
public interface IAircraftTelemetryAdapter
{
    string Id { get; }
    string DisplayName { get; }
    int Priority { get; }
    IAsyncEnumerable<FlightSample> ReadAsync(CancellationToken cancellationToken);
}

public sealed record AircraftAdapterHealth(
    string Id, string DisplayName, int Priority, bool Running,
    DateTimeOffset? LastSampleAt, string? LastError);

/// <summary>
/// Runs multiple optional aircraft/FMS adapters independently. The freshest valid sample
/// from the highest-priority healthy adapter is forwarded as the aircraft fallback source.
/// An adapter exception or stale stream never terminates the other readers or the ATC session.
/// </summary>
public sealed class AircraftAdapterCoordinator : IAsyncDisposable
{
    private sealed class State(IAircraftTelemetryAdapter adapter)
    {
        public IAircraftTelemetryAdapter Adapter { get; } = adapter;
        public FlightSample? Latest;
        public bool Running;
        public string? LastError;
    }

    private readonly object gate = new();
    private readonly FlightInputs inputs;
    private readonly State[] states;
    private readonly TimeSpan freshness;
    private readonly TimeSpan pollInterval;
    private CancellationTokenSource? stop;
    private Task[] readers = Array.Empty<Task>();
    private Task? monitor;
    private bool disposed;
    private string? selectedId;

    public AircraftAdapterCoordinator(
        FlightInputs inputs,
        IEnumerable<IAircraftTelemetryAdapter> adapters,
        TimeSpan? freshness = null,
        TimeSpan? pollInterval = null)
    {
        this.inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        ArgumentNullException.ThrowIfNull(adapters);
        this.freshness = freshness ?? TimeSpan.FromSeconds(5);
        this.pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(250);
        if (this.freshness <= TimeSpan.Zero || this.pollInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(freshness));

        var materialized = adapters.ToArray();
        if (materialized.Any(x => x is null || string.IsNullOrWhiteSpace(x.Id) ||
            string.IsNullOrWhiteSpace(x.DisplayName)))
            throw new ArgumentException("Every aircraft adapter requires a stable ID and display name.", nameof(adapters));
        if (materialized.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != materialized.Length)
            throw new ArgumentException("Aircraft adapter IDs must be unique.", nameof(adapters));
        states = materialized.Select(x => new State(x)).ToArray();
    }

    public IReadOnlyList<AircraftAdapterHealth> Health
    {
        get
        {
            lock (gate)
                return states.Select(x => new AircraftAdapterHealth(x.Adapter.Id, x.Adapter.DisplayName,
                    x.Adapter.Priority, x.Running, x.Latest?.At, x.LastError)).ToArray();
        }
    }

    public string? SelectedAdapterId
    {
        get { lock (gate) return selectedId; }
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException(nameof(AircraftAdapterCoordinator));
            if (stop is not null) throw new InvalidOperationException("Aircraft adapter coordinator already started.");
            stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            foreach (var state in states) state.Running = true;
            readers = states.Select(state => ReadLoopAsync(state, stop.Token)).ToArray();
            monitor = MonitorAsync(stop.Token);
            return Task.CompletedTask;
        }
    }

    private async Task ReadLoopAsync(State state, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var sample in state.Adapter.ReadAsync(cancellationToken)
                .WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                var now = DateTimeOffset.UtcNow;
                if (!sample.IsUsable(now)) continue;
                lock (gate)
                {
                    if (state.Latest is null || sample.At > state.Latest.At)
                        state.Latest = sample;
                }
            }
            lock (gate) state.Running = false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            lock (gate) state.Running = false;
        }
        catch (Exception ex)
        {
            lock (gate)
            {
                state.Running = false;
                state.LastError = ex.GetType().Name + ": " + ex.Message;
            }
        }
    }

    private async Task MonitorAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(pollInterval);
        try
        {
            do
            {
                var now = DateTimeOffset.UtcNow;
                FlightSample? selected = null;
                string? id = null;
                lock (gate)
                {
                    var winner = states
                        .Where(x => x.Running && x.Latest is { } sample &&
                            sample.IsUsable(now) && now - sample.At <= freshness)
                        .OrderByDescending(x => x.Adapter.Priority)
                        .ThenByDescending(x => x.Latest!.At)
                        .FirstOrDefault();
                    if (winner is not null)
                    {
                        selected = winner.Latest;
                        id = winner.Adapter.Id;
                    }
                }
                inputs.Publish(FlightSource.AircraftAdapter, selected, now);
                lock (gate) selectedId = id;
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        Task[] pending;
        Task? monitoring;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            stop?.Cancel();
            pending = readers;
            monitoring = monitor;
        }

        try
        {
            if (monitoring is not null) await monitoring.ConfigureAwait(false);
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
        finally
        {
            inputs.Publish(FlightSource.AircraftAdapter, null, DateTimeOffset.UtcNow);
            lock (gate)
            {
                stop?.Dispose();
                stop = null;
                selectedId = null;
                foreach (var state in states) state.Running = false;
            }
        }
    }
}
