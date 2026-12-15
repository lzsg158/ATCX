using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;

namespace ATCX.Core.Recording;

public enum FlightEventKind
{
    Start, End, Phase, Link, Ownership, PilotReport, AtcContact, ControllerInput, Clearance, Readback, Traffic
}

public enum RecordedAction
{
    Issue, AmendAltitude, ReviewVertical, IssueRunway, Readback, Finish, Cancel, Offer,
    Respond, Link, Publish, Withdraw, Movement, Unknown
}

// Only closed vocabularies and numeric evidence. No names, audio, transcripts,
// procedure strings, geographic positions or credentials can enter this schema.
public sealed record TrafficSummary(int Ai, int Multiplayer, int Training, int Unclassified, int Stale);
public sealed record FlightEvent(long Sequence, long ElapsedTicks, FlightEventKind Kind,
    FlightPhase Phase, ControllerPosition Seat, long OwnerRevision, bool Connected,
    Language? Language = null, TrackingMode? Tracking = null, NavigationMode? Navigation = null,
    RecordedAction? Action = null, bool? Accepted = null, long? ClearanceId = null,
    ClearanceKind? Instruction = null, ClearanceStatus? Status = null, int? AltitudeFeet = null,
    TrafficSummary? Traffic = null, bool ClockAdjusted = false);

public sealed class FlightRecording
{
    internal FlightRecording(Guid session, long dropped, FlightEvent[] events)
    {
        Session = session;
        Dropped = dropped;
        Events = Array.AsReadOnly(events);
    }

    public Guid Session { get; }
    public long Dropped { get; }
    public IReadOnlyList<FlightEvent> Events { get; }
}

/// <summary>
/// One per SimulationControllerDriver. Internal Core observers do not execute user callbacks,
/// read sensors, invoke adapters, schedule work or access disk. Snapshot on demand.
/// </summary>
public sealed class FlightRecorder
{
    public const int MaxEvents = 65536;
    private readonly object gate = new();
    private readonly Queue<FlightEvent> entries = new();
    private readonly Guid session = Guid.NewGuid();
    private readonly int capacity;
    private DateTimeOffset? start;
    private long sequence, elapsed;
    private FlightPhase phase;
    private ControllerPosition owner;
    private long revision;
    private bool connected, ended;

    internal FlightRecorder(FlightAutomation host, int capacity)
    {
        if (capacity is < 2 or > MaxEvents) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
        phase = host.Session.Phase;
        owner = host.Handoffs.Owner;
        revision = host.Handoffs.Id;
        connected = host.Clearances.Connected;
    }

    public FlightRecording Snapshot()
    {
        lock (gate) return new(session, sequence - entries.Count, entries.ToArray());
    }

    private void Add(DateTimeOffset now, FlightEvent item)
    {
        if (ended) return;
        if (start is null)
        {
            start = now;
            entries.Enqueue(new(++sequence, 0, FlightEventKind.Start, phase, owner, revision, connected));
        }
        var ticks = (now - start.Value).Ticks;
        var adjusted = ticks < elapsed;
        elapsed = Math.Max(elapsed, ticks);
        if (entries.Count == capacity) entries.Dequeue();
        entries.Enqueue(item with { Sequence = ++sequence, ElapsedTicks = elapsed, ClockAdjusted = adjusted });
    }

    private FlightEvent New(FlightEventKind kind) => new(0, 0, kind, phase, owner, revision, connected);

    internal void Observe(FlightAutomation host, DateTimeOffset now, FlightContact? contact = null,
        bool pilot = false, SimulationInput? input = null, bool accepted = false, bool closing = false)
    {
        lock (gate)
        {
            if (ended) return;
            if (pilot) Add(now, New(FlightEventKind.PilotReport) with { Language = contact?.Language });
            if (input is not null)
            {
                var action = input switch
                {
                    SimulationInput.Issue => RecordedAction.Issue,
                    SimulationInput.AmendAltitude => RecordedAction.AmendAltitude,
                    SimulationInput.ReviewVertical => RecordedAction.ReviewVertical,
                    SimulationInput.IssueRunway => RecordedAction.IssueRunway,
                    SimulationInput.Readback => RecordedAction.Readback,
                    SimulationInput.Finish => RecordedAction.Finish,
                    SimulationInput.Cancel => RecordedAction.Cancel,
                    SimulationInput.Offer => RecordedAction.Offer,
                    SimulationInput.Respond => RecordedAction.Respond,
                    SimulationInput.Link => RecordedAction.Link,
                    SimulationInput.Publish => RecordedAction.Publish,
                    SimulationInput.Withdraw => RecordedAction.Withdraw,
                    SimulationInput.Movement => RecordedAction.Movement,
                    _ => RecordedAction.Unknown
                };
                Add(now, New(FlightEventKind.ControllerInput) with { Action = action, Accepted = accepted });
            }
            if (phase != host.Session.Phase)
            {
                phase = host.Session.Phase;
                Add(now, New(FlightEventKind.Phase));
            }
            if (owner != host.Handoffs.Owner || revision != host.Handoffs.Id)
            {
                (owner, revision) = (host.Handoffs.Owner, host.Handoffs.Id);
                Add(now, New(FlightEventKind.Ownership));
            }
            if (connected != host.Clearances.Connected)
            {
                connected = host.Clearances.Connected;
                Add(now, New(FlightEventKind.Link));
            }
            if (contact is not null)
                Add(now, New(FlightEventKind.AtcContact) with
                {
                    Seat = contact.Seat, Language = contact.Language,
                    Tracking = contact.Tracking, Navigation = contact.Navigation
                });
            if (closing)
            {
                Add(now, New(FlightEventKind.End));
                ended = true;
            }
        }
    }

    internal void Clearance(ClearanceRecord issued)
    {
        lock (gate)
            Add(issued.UpdatedAt, New(FlightEventKind.Clearance) with
            {
                Phase = issued.Phase, Seat = issued.Owner, OwnerRevision = issued.OwnerRevision,
                ClearanceId = issued.Id, Instruction = issued.Instruction.Kind, Status = issued.Status,
                AltitudeFeet = issued.Instruction.AltitudeFeet
            });
    }

    internal void Readback(DateTimeOffset now, long id, bool accepted)
    {
        lock (gate) Add(now, New(FlightEventKind.Readback) with { ClearanceId = id, Accepted = accepted });
    }

    /// <summary>
    /// Snapshot supplied by the host, not a traffic provider. Use TrafficUnavailable on source loss;
    /// an empty snapshot means known zero targets. Never promote unidentified objects.
    /// </summary>
    public void Traffic(ReadOnlySpan<AccRadarTrack> tracks, DateTimeOffset now)
    {
        int ai = 0, multiplayer = 0, training = 0, unclassified = 0, stale = 0;
        foreach (var track in tracks)
        {
            if (track is null || track.Source == AccTrafficSource.OwnAircraft) continue;
            if (track.Source != AccTrafficSource.TrainingTarget && !TrafficAttribution.Fresh(track.UpdatedAtUtc, now))
            { stale++; continue; }
            switch (track.Source)
            {
                case AccTrafficSource.AiAircraft: ai++; break;
                case AccTrafficSource.MultiplayerAircraft: multiplayer++; break;
                case AccTrafficSource.TrainingTarget: training++; break;
                default: unclassified++; break;
            }
        }
        var snapshot = new TrafficSummary(ai, multiplayer, training, unclassified, stale);
        lock (gate)
        {
            // A change timeline, not one redundant row per high-rate SimConnect callback.
            if (snapshot == lastTraffic) return;
            lastTraffic = snapshot;
            Add(now, New(FlightEventKind.Traffic) with { Traffic = snapshot });
        }
    }

    private TrafficSummary? lastTraffic;

    public void TrafficUnavailable(DateTimeOffset now)
    {
        lock (gate)
        {
            if (lastTraffic is null && trafficLost) return;
            lastTraffic = null;
            trafficLost = true;
            Add(now, New(FlightEventKind.Traffic));
        }
    }

    private bool trafficLost;
}
