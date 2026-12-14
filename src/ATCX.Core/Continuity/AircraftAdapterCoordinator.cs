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
    // Null for independent generic providers. Model-specific sources require a fresh host binding.
    string? RequiredFamilyId => null;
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
        public string Id { get; } = adapter.Id;
        public string Name { get; } = adapter.DisplayName;
        public int Priority { get; } = adapter.Priority;
        public string? Family { get; } = adapter.RequiredFamilyId;
        public object Stream = new();
        public DateTimeOffset? LastSampleAt;
        public FlightSample? Latest;
        public bool Running;
        public string? LastError;
    }

    private readonly object gate = new();
    private readonly FlightInputs inputs;
    private readonly State[] states;
    private readonly TimeSpan freshness;
    private readonly TimeProvider time;
    private readonly TimeSpan pollInterval;
    private CancellationTokenSource? stop;
    private readonly TimeSpan retryInterval;
    private Task? supervision;
    private Task? disposal;
    private bool disposed;
    private string? selectedId;

    private string? family, title;
    private long modelRevision;
    private DateTimeOffset? boundAt, lastIdentity;

    public void ObserveModel(string? selectedFamily, string? aircraftTitle, DateTimeOffset at, long revision = 0)
    {
        lock (gate)
        {
            if (disposed || revision < modelRevision || at < lastIdentity || at > time.GetUtcNow()) return;
            if (string.IsNullOrWhiteSpace(aircraftTitle)) selectedFamily = null;
            if (revision != modelRevision || family != selectedFamily || title != aircraftTitle ||
                lastIdentity.HasValue && at - lastIdentity.Value > freshness)
            {
                modelRevision = revision;
                family = selectedFamily;
                title = aircraftTitle;
                boundAt = at;
                foreach (var state in states.Where(s => s.Family is not null))
                {
                    state.Latest = null;
                    state.Stream = new object();
                    if (state.Id != selectedId) continue;
                    inputs.PublishAdapter(null, null, time.GetUtcNow());
                    selectedId = null;
                }
            }
            lastIdentity = at;
        }
    }

    private bool Eligible(State state, FlightSample sample, DateTimeOffset now) =>
        state.Family is null || state.Family == family && sample.At >= boundAt &&
        now >= lastIdentity && now - lastIdentity <= freshness;

    public AircraftAdapterCoordinator(
        FlightInputs inputs,
        IEnumerable<IAircraftTelemetryAdapter> adapters,
        TimeSpan? freshness = null,
        TimeSpan? pollInterval = null, TimeSpan? retryInterval = null, TimeProvider? timeProvider = null)
    {
        this.inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        ArgumentNullException.ThrowIfNull(adapters);
        time = timeProvider ?? TimeProvider.System;
        this.freshness = freshness ?? TimeSpan.FromSeconds(5);
        this.pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(250);
        this.retryInterval = retryInterval ?? TimeSpan.FromSeconds(5);
        if (this.freshness <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(freshness));
        if (this.pollInterval.TotalMilliseconds is < 1 or > 4294967294)
            throw new ArgumentOutOfRangeException(nameof(pollInterval));
        if (this.retryInterval.TotalMilliseconds is < 1 or > 4294967294)
            throw new ArgumentOutOfRangeException(nameof(retryInterval));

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
                return states.Select(x => new AircraftAdapterHealth(x.Id, x.Name,
                    x.Priority, x.Running, x.LastSampleAt, x.LastError)).ToArray();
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
            var token = stop.Token;
            supervision = Task.Run(() => SuperviseAsync(token));
            return Task.CompletedTask;
        }
    }

    private async Task ReadLoopAsync(State state, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            lock (gate)
            {
                if (disposed || token.IsCancellationRequested) return;
                state.Running = true;
                state.Stream = new object();
            }

            string? error = null;
            try
            {
                await foreach (var sample in state.Adapter.ReadAsync(token)
                    .WithCancellation(token).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    var now = time.GetUtcNow();
                    if (!sample.IsUsable(now)) continue;
                    lock (gate)
                    {
                        if (disposed || token.IsCancellationRequested) return;
                        if (!Eligible(state, sample, now)) continue;
                        if (state.Latest is null || sample.At > state.Latest.At)
                        {
                            state.Latest = sample;
                            state.LastSampleAt = sample.At;
                            state.LastError = null;
                        }
                    }
                }
                error = "Stream ended";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) { error = ex.GetType().Name; }
            finally
            {
                lock (gate)
                {
                    state.Running = false;
                    state.Latest = null;
                    if (error is not null) state.LastError = error;
                }
            }
            try { await Task.Delay(retryInterval, token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        }
    }

    private async Task SuperviseAsync(CancellationToken token)
    {
        // Third-party readers can block before the first await or register slow cancellation
        // handlers. Isolate them from the UI thread and the monitor's cancellation token.
        if (token.IsCancellationRequested) return;
        var readerStop = new CancellationTokenSource();
        var readerToken = readerStop.Token;
        var readers = states.Select(state => Task.Run(() => ReadLoopAsync(state, readerToken))).ToArray();
        using var timer = new PeriodicTimer(pollInterval);
        try
        {
            while (!token.IsCancellationRequested)
            {
                lock (gate)
                {
                    if (disposed || token.IsCancellationRequested) break;
                    var now = time.GetUtcNow();
                    var winner = states
                        .Where(x => x.Running && x.Latest is { } sample &&
                            Eligible(x, sample, now) && sample.IsUsable(now) && now - sample.At <= freshness)
                        .OrderByDescending(x => x.Priority)
                        .ThenByDescending(x => x.Family is not null)
                        .ThenByDescending(x => x.Latest!.At)
                        .ThenBy(x => x.Id, StringComparer.Ordinal)
                        .FirstOrDefault();
                    inputs.PublishAdapter(winner?.Stream, winner?.Latest, now);
                    selectedId = winner?.Id;
                }
                if (!await timer.WaitForNextTickAsync(token).ConfigureAwait(false)) break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            lock (gate)
            {
                inputs.PublishAdapter(null, null, time.GetUtcNow());
                selectedId = null;
                foreach (var state in states) { state.Running = false; state.Latest = null; }
            }
            // Request cancellation immediately. Late readers cannot publish to the mailbox.
            // Dispose the CTS only after callbacks and readers have actually finished.
            var cleanup = DrainAsync(readerStop, readers);
            await Task.WhenAny(cleanup, Task.Delay(500)).ConfigureAwait(false);
        }
    }

    private static async Task DrainAsync(CancellationTokenSource source, Task[] readers)
    {
        try { await Task.WhenAll(readers.Append(source.CancelAsync())).ConfigureAwait(false); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
        finally { source.Dispose(); }
    }

    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            disposed = true;
            disposal ??= DisposeCoreAsync();
            return new ValueTask(disposal);
        }
    }

    private async Task DisposeCoreAsync()
    {
        if (stop is null) return;
        await stop.CancelAsync().ConfigureAwait(false);
        try { if (supervision is not null) await supervision.ConfigureAwait(false); }
        finally { stop.Dispose(); }
    }
}
