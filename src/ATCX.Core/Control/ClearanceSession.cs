using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Engine;

namespace ATCX.Core.Control;

public enum ClearanceKind { Route, Pushback, Taxi, Cross, Takeoff, Climb, Maintain, Descend, Approach, Land, HoldPosition }
public enum ClearanceStatus { AwaitingReadback, Active, Completed, Cancelled, Rejected, Expired, Interrupted, Executing }
public enum ClearanceFailure
{
    None, OutOfOrder, Busy, WrongOwnerOrPhase, InsufficientEvidence, Unauthorized,
    InvalidParameters, RunwayNotReserved, WrongReadback, Expired, Disconnected
}

/// <summary>Route is an exact reviewed reference, never free-form radio text or an inferred procedure.</summary>
public sealed record ClearanceInstruction(ClearanceKind Kind, string? Route = null,
    int? AltitudeFeet = null, string? Runway = null);

public sealed record ClearanceRecord(long Id, ClearanceInstruction Instruction, ControllerPosition Owner,
    long OwnerRevision, FlightPhase Phase, ClearanceStatus Status, DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt, DateTimeOffset UpdatedAt)
{
    public bool IsOperationalClearance => false;
}

/// <summary>
/// One session per flight on the flight event loop. Only a trusted simulation controller calls
/// TryIssue; pilot text, speech recognition, telemetry, plans and LLM output cannot issue anything.
/// Readback matches immutable parameters. Runway operations finish only on physical observations.
/// Controller changes, loss of evidence or timeouts require a new instruction with a higher id.
/// </summary>
public sealed partial class ClearanceSession
{
    private readonly FlightContinuityEngine flight;
    private readonly Func<ControllerPosition> owner;
    private readonly Func<bool> handoffPending;
    private readonly Func<long> ownerRevision;
    private readonly Func<ClearanceInstruction, bool>? routeVerified;
    private readonly RunwaySafetyGate? sharedGate;
    private NavigationEvidence? issuedNavigation;
    private (TrackingMode Mode, long Revision) observedSource;
    private object? issuedBinding;
    private Func<DateTimeOffset, bool>? validateReservation;
    private Action<DateTimeOffset>? releaseReservation;
    private DateTimeOffset? lastEvent;

    public ClearanceSession(FlightContinuityEngine flight, Func<ControllerPosition> owner,
        Func<bool> handoffPending, Func<long> ownerRevision,
        Func<ClearanceInstruction, bool>? routeVerified = null, RunwaySafetyGate? gate = null)
    {
        this.flight = flight ?? throw new ArgumentNullException(nameof(flight));
        this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
        this.handoffPending = handoffPending ?? throw new ArgumentNullException(nameof(handoffPending));
        this.ownerRevision = ownerRevision ?? throw new ArgumentNullException(nameof(ownerRevision));
        this.routeVerified = routeVerified;
        sharedGate = gate;
        BindAltitudeHistory();
    }

    public FlightIdentity Flight => flight.Flight;
    internal ATCX.Core.Recording.FlightRecorder? Recorder { get; set; }
    private ClearanceRecord? current;
    public ClearanceRecord? Current
    {
        get => current;
        private set
        {
            current = value;
            if (value is not null) Recorder?.Clearance(value);
        }
    }
    public ClearanceFailure Failure { get; private set; }
    public bool Connected { get; private set; } = true;
    public bool BlocksHandoff => !Connected || Open || movement is not null;
    private bool Open => Current?.Status is ClearanceStatus.AwaitingReadback or ClearanceStatus.Active or ClearanceStatus.Executing;

    public bool TryIssue(long id, ClearanceInstruction instruction, OperationalContext? context, DateTimeOffset now)
        => TrackAltitude(AltitudeAction.Issue, id, instruction, now, IssueCore(id, instruction, context, now));

    // Only the runway gate's partial extension can bind a real reservation to a runway action.
    private bool IssueCore(long id, ClearanceInstruction instruction, OperationalContext? context,
        DateTimeOffset now, Func<bool>? reserve = null, Func<DateTimeOffset, bool>? validate = null,
        Action<DateTimeOffset>? release = null)
    {
        if (id <= (Current?.Id ?? 0) || (IsAltitude(instruction) && (id <= LastAltitudeId || id == long.MaxValue)) ||
            IsLate(now) || now == DateTimeOffset.MaxValue) return Deny(ClearanceFailure.OutOfOrder);
        Advance(now);
        if (Open || movement is not null) return Deny(ClearanceFailure.Busy);
        if (!Connected) return Deny(ClearanceFailure.Disconnected);
        if (instruction is null || !ValidShape(instruction)) return Deny(ClearanceFailure.InvalidParameters);
        var seat = owner();
        if (!Check(instruction, seat, context, now)) return false;
        if (instruction.Kind is ClearanceKind.Cross or ClearanceKind.Takeoff or ClearanceKind.Land &&
            (validate is null || release is null || reserve?.Invoke() != true))
            return Deny(ClearanceFailure.RunwayNotReserved);

        validateReservation = validate;
        releaseReservation = release;
        issuedNavigation = NeedsNavigation(instruction) ? flight.Navigation : null;
        return Publish(id, instruction, seat, now);
    }

    private bool Publish(long id, ClearanceInstruction instruction, ControllerPosition seat, DateTimeOffset now,
        long? replaces = null)
    {
        Current = new(id, instruction, seat, ownerRevision(), flight.Phase, ClearanceStatus.AwaitingReadback,
            now, Deadline(now, 45), now);
        Failure = ClearanceFailure.None;
        if (IsAltitude(instruction))
            Journal(replaces.HasValue ? AltitudeAction.Amend : AltitudeAction.Issue, id, instruction, now, replaces);
        OnTransition();
        return true;
    }

    public bool TryReadback(long id, string callsign, ClearanceInstruction echo, OperationalContext? context,
        DateTimeOffset now) => TryReadback(id, callsign, echo, context, now, CancellationToken.None);

    /// <summary>A superseded request can veto but never grant a readback during synchronous evidence review.</summary>
    public bool TryReadback(long id, string callsign, ClearanceInstruction echo, OperationalContext? context,
        DateTimeOffset now, CancellationToken superseded)
    {
        var accepted = TrackAltitude(AltitudeAction.Readback, id, echo, now,
            ReadbackCore(id, callsign, echo, context, now, superseded));
        Recorder?.Readback(now, id, accepted);
        return accepted;
    }

    private bool ReadbackCore(long id, string callsign, ClearanceInstruction echo, OperationalContext? context,
        DateTimeOffset now, CancellationToken superseded)
    {
        if (superseded.IsCancellationRequested || !Targets(id, callsign) || Current!.Status != ClearanceStatus.AwaitingReadback)
            return Deny(ClearanceFailure.OutOfOrder);
        if (!Recheck(context, now)) return false;
        // Recheck can call a route verifier which replaces the input before returning.
        if (superseded.IsCancellationRequested) return Deny(ClearanceFailure.OutOfOrder);
        if (echo != Current.Instruction)
        {
            OnMismatch();
            return Deny(ClearanceFailure.WrongReadback);
        }
        // All instructions have a readback deadline. After readback an altitude
        // constraint is observation-bound, not a generic 120-second action.
        var active = Current with
        {
            Status = ClearanceStatus.Active, UpdatedAt = now,
            ExpiresAt = IsAltitude(echo) ? DateTimeOffset.MaxValue : Deadline(now, 120)
        };
        if (IsAltitude(echo) && !MirrorReadback(active))
        {
            Failure = ClearanceFailure.InsufficientEvidence;
            Finish(ClearanceStatus.Interrupted, now);
            return false;
        }
        Current = active;
        if (IsAltitude(echo)) Journal(AltitudeAction.Readback, id, echo, now);
        OnTransition();
        return true;
    }

    public bool TryComplete(long id, OperationalContext? context, DateTimeOffset now)
    {
        return TrackAltitude(AltitudeAction.Complete, id, null, now, CompleteCore(id, context, now));
    }

    private bool CompleteCore(long id, OperationalContext? context, DateTimeOffset now)
    {
        if (Current?.Id != id || Current.Status != ClearanceStatus.Active)
            return Deny(ClearanceFailure.OutOfOrder);
        if (Current.Instruction.Runway is not null)
        {
            Refresh(now);
            return Deny(ClearanceFailure.InsufficientEvidence);
        }
        if (!Recheck(context, now)) return false;
        if (!GroundCompletionAllowed(Current, now)) return Deny(ClearanceFailure.InsufficientEvidence);
        if (IsAltitude(Current.Instruction) && !ReachedAltitude(Current))
            return Deny(ClearanceFailure.InsufficientEvidence);
        Finish(ClearanceStatus.Completed, now);
        return true;
    }

    public bool TryCancel(long id, DateTimeOffset now) =>
        TrackAltitude(AltitudeAction.Cancel, id, null, now, Close(id, ClearanceStatus.Cancelled, now));

    private bool Close(long id, ClearanceStatus status, DateTimeOffset now)
    {
        if (!Open || Current!.Id != id || IsLate(now)) return Deny(ClearanceFailure.OutOfOrder);
        Advance(now);
        if (!Open) return false;
        Finish(status, now);
        return true;
    }

    private bool Targets(long id, string callsign) => Current?.Id == id &&
        string.Equals(Flight.Callsign, callsign, StringComparison.OrdinalIgnoreCase);

    private bool Recheck(OperationalContext? context, DateTimeOffset now)
    {
        if (IsLate(now) || now == DateTimeOffset.MaxValue) return Deny(ClearanceFailure.OutOfOrder);
        Advance(now);
        if (!Open) return false;
        if (Check(Current!.Instruction, Current.Owner, context, now,
            tracking: Current.Status == ClearanceStatus.Active)) return true;
        Finish(ClearanceStatus.Interrupted, now);
        return false;
    }

    /// <summary>Call on every simulation tick even when the radio is idle.</summary>
    public void Refresh(DateTimeOffset now)
    {
        if (!IsLate(now)) Advance(now);
    }

    // A silent flight tick also advances time. A late callback cannot consume, cancel,
    // or disconnect an instruction just because its own event stream is quiet.
    private bool IsLate(DateTimeOffset now) => now < lastEvent || flight.IsLate(now);

    // Called only from the bound, sequenced FlightAutomation.Observe milestone path.
    // Neither a radio report nor a regular tick can supply a carry-forward event.
    internal void ObserveGroundStart(FlightMilestone start, DateTimeOffset now)
    {
        if (!IsLate(now)) Advance(now, start);
    }

    private bool GroundStartAllowed(ClearanceRecord item, FlightMilestone? start, DateTimeOffset now)
    {
        if (!Connected || item.Status != ClearanceStatus.Active || item.Owner != ControllerPosition.Ground ||
            start is null || start.Flight != Flight || start.Airport != Flight.Origin || start.Runway is not null ||
            start.Observation is not { Mode: TrackingMode.Simulator, Binding: not null,
                Sample: { Simulator.CanCorrelate: true, OnGround: true, GroundSpeedKnots: > 1 } sample } ||
            sample.At <= item.UpdatedAt || !sample.IsUsable(now) || now - sample.At > TimeSpan.FromSeconds(3))
            return false;
        var live = flight.Inputs.Observe(now);
        return ReferenceEquals(live.Sample, sample) && ReferenceEquals(live.Binding, start.Observation.Binding) &&
            live.SourceRevision == start.Observation.SourceRevision && MatchesGroundSource(live, now) &&
            (item.Instruction.Kind, item.Phase, flight.Phase, start.Kind) is
                (ClearanceKind.Pushback, FlightPhase.AtStand, FlightPhase.Pushback, FlightMilestoneKind.PushbackStarted) or
                (ClearanceKind.Taxi, FlightPhase.Pushback, FlightPhase.TaxiOut, FlightMilestoneKind.TaxiOutStarted);
    }

    private void Advance(DateTimeOffset now, FlightMilestone? groundStart = null)
    {
        lastEvent = now;
        if (flight.AltitudeSession == altitudeSession && AltitudeAudit.Count != 0 &&
            flight.AltitudeHistory.AsOf != now)
            flight.AltitudeHistory = flight.AltitudeHistory with { AsOf = now };
        Failure = ClearanceFailure.None;
        if (!Open) return;
        if (now >= Current!.ExpiresAt)
        {
            Failure = ClearanceFailure.Expired;
            Finish(ClearanceStatus.Expired, now);
            return;
        }
        var carryGround = groundStart != null && GroundStartAllowed(Current, groundStart, now);
        if (owner() != Current.Owner || ownerRevision() != Current.OwnerRevision || handoffPending() ||
            (Current.Status != ClearanceStatus.Executing && flight.Phase != Current.Phase &&
                !AltitudeTransitionAllowed(Current) && !carryGround) ||
            flight.Unable || flight.IsHolding || !VerticalAuthorityValid(Current.Instruction, now))
            Failure = ClearanceFailure.WrongOwnerOrPhase;
        else if (Current.Status == ClearanceStatus.Executing)
        {
            if (!ExecutionValid(now)) Failure = ClearanceFailure.InsufficientEvidence;
        }
        else if (!HasEvidence(Current.Instruction, now, tracking: Current.Status == ClearanceStatus.Active) ||
            validateReservation?.Invoke(now) == false ||
            (issuedNavigation is not null && flight.Navigation != issuedNavigation))
            Failure = ClearanceFailure.InsufficientEvidence;
        if (Failure != ClearanceFailure.None) Finish(ClearanceStatus.Interrupted, now);
        else if ((IsAltitude(Current.Instruction) || carryGround) && flight.Phase != Current.Phase)
            Current = Current with { Phase = flight.Phase }; // Preserve the id, readback time and mirror.
    }

    private void Finish(ClearanceStatus status, DateTimeOffset now, long? replacedBy = null)
    {
        Current = Current! with { Status = status, UpdatedAt = now };
        if (IsAltitude(Current.Instruction)) CloseAltitude(Current, now, replacedBy);
        var release = releaseReservation;
        releaseReservation = null;
        runwayLease = null;
        validateReservation = null;
        issuedNavigation = null;
        release?.Invoke(now);
        OnTransition();
    }

    private bool Deny(ClearanceFailure failure) { Failure = failure; return false; }

    // Simulation timing policy; repeat prompts do not extend these deadlines.
    private static DateTimeOffset Deadline(DateTimeOffset now, int seconds) =>
        DateTimeOffset.MaxValue - now < TimeSpan.FromSeconds(seconds)
            ? DateTimeOffset.MaxValue : now.ToUniversalTime().AddSeconds(seconds);

    private static bool NeedsNavigation(ClearanceInstruction value) =>
        value.Kind is ClearanceKind.Route or ClearanceKind.Approach;

    private static bool ValidShape(ClearanceInstruction value) => value.Kind switch
    {
        ClearanceKind.Route or ClearanceKind.Pushback or ClearanceKind.Taxi or ClearanceKind.Approach =>
            value.AltitudeFeet is null && value.Runway is null && value.Route is { Length: > 0 and <= 64 } route &&
            char.IsAsciiLetterOrDigit(route[0]) && route.All(c => char.IsAsciiLetterUpper(c) ||
                char.IsAsciiDigit(c) || c is '-' or '/'),
        ClearanceKind.HoldPosition => value.Route is null && value.Runway is null && value.AltitudeFeet is null,
        ClearanceKind.Climb or ClearanceKind.Maintain or ClearanceKind.Descend =>
            value.Route is null && value.Runway is null && value.AltitudeFeet is > 0 and <= 60000,
        ClearanceKind.Cross or ClearanceKind.Takeoff or ClearanceKind.Land =>
            value.Route is null && value.AltitudeFeet is null && !string.IsNullOrWhiteSpace(value.Runway),
        _ => false
    };

    private static bool Permitted(ClearanceKind kind, ControllerPosition seat, FlightPhase phase) =>
        (seat, phase) switch
        {
            (ControllerPosition.Clearance, FlightPhase.AtStand) => kind == ClearanceKind.Route,
            (ControllerPosition.Ground, FlightPhase.AtStand) => kind == ClearanceKind.Pushback,
            (ControllerPosition.Ground, FlightPhase.Pushback or FlightPhase.TaxiOut or FlightPhase.TaxiIn) =>
                kind is ClearanceKind.Taxi or ClearanceKind.HoldPosition,
            (ControllerPosition.Tower, FlightPhase.TaxiOut) => kind is ClearanceKind.Cross or ClearanceKind.Takeoff or ClearanceKind.HoldPosition,
            (ControllerPosition.Tower, FlightPhase.TaxiIn) => kind is ClearanceKind.Cross or ClearanceKind.HoldPosition,
            (ControllerPosition.Tower, FlightPhase.Final) => kind == ClearanceKind.Land,
            (ControllerPosition.Departure, FlightPhase.Climb) => kind is ClearanceKind.Climb or ClearanceKind.Maintain,
            (ControllerPosition.Center, FlightPhase.Climb or FlightPhase.Cruise or FlightPhase.Descent) =>
                kind is ClearanceKind.Climb or ClearanceKind.Maintain or ClearanceKind.Descend,
            (ControllerPosition.Approach, FlightPhase.Descent or FlightPhase.Approach) =>
                kind is ClearanceKind.Approach or ClearanceKind.Maintain or ClearanceKind.Descend,
            _ => false
        };

    private bool Check(ClearanceInstruction value, ControllerPosition seat, OperationalContext? context,
        DateTimeOffset now, bool tracking = false)
    {
        // Only revalidate an already acknowledged pushback in motion. Do not widen issuance.
        var movingPushback = tracking && seat == ControllerPosition.Ground && flight.Phase == FlightPhase.Pushback &&
            Current is { Phase: FlightPhase.Pushback, Status: ClearanceStatus.Active,
                Instruction.Kind: ClearanceKind.Pushback } active && active.Instruction == value;
        if (handoffPending() || flight.Unable || flight.IsHolding ||
            (!movingPushback && !Permitted(value.Kind, seat, flight.Phase)) ||
            !VerticalAuthorityValid(value, now))
            return Deny(ClearanceFailure.WrongOwnerOrPhase);
        if (context is null || context.Authority != AuthorityMode.AuthorizedSimulation)
            return Deny(ClearanceFailure.Unauthorized);
        if (!HasEvidence(value, now, tracking) || !context.TrafficPictureFresh ||
            !context.WeatherCurrent || !context.RunwayStatusVerified ||
            !MatchesAirport(context.AirportIcao, seat))
            return Deny(ClearanceFailure.InsufficientEvidence);

        var intent = value.Kind switch
        {
            ClearanceKind.Pushback => PilotIntent.RequestPushback,
            ClearanceKind.Taxi or ClearanceKind.Cross => PilotIntent.RequestTaxi,
            ClearanceKind.Takeoff => PilotIntent.RequestTakeoff,
            ClearanceKind.Land => PilotIntent.RequestLanding,
            ClearanceKind.Descend => PilotIntent.RequestDescent,
            ClearanceKind.Approach => PilotIntent.RequestApproach,
            _ => PilotIntent.Unknown
        };
        if (intent != PilotIntent.Unknown &&
            SafetyGate.Evaluate(intent, new AircraftState(true), context).Status != DecisionStatus.TrainingAdvisory)
            return Deny(ClearanceFailure.InsufficientEvidence);
        if (value.Runway is not null && (context.ActiveRunway != value.Runway || context.RunwayOccupied != false))
            return Deny(ClearanceFailure.InsufficientEvidence);
        return true;
    }

    private bool MatchesAirport(string? airport, ControllerPosition seat)
    {
        if (airport is not { Length: 4 } || !airport.All(char.IsAsciiLetterUpper)) return false;
        if (flight.Phase == FlightPhase.Climb && flight.LastGoAroundAt.HasValue) return airport == Flight.Destination;
        if (seat == ControllerPosition.Center) return airport == Flight.Origin || airport == Flight.Destination;
        return airport == (flight.Phase is FlightPhase.Descent or FlightPhase.Approach or FlightPhase.Final or
            FlightPhase.TaxiIn ? Flight.Destination : Flight.Origin);
    }

    private bool HasEvidence(ClearanceInstruction value, DateTimeOffset now, bool tracking = false)
    {
        var observation = flight.Inputs.Observe(now);
        var source = (observation.Mode, observation.SourceRevision);
        if (Open && source != observedSource) return false;
        // A backup can attach and detach between issue and readback without
        // changing the primary revision. Never carry pending authorization
        // over that gap. Active taxi endpoints retain their own stop checks.
        if (Current?.Status == ClearanceStatus.AwaitingReadback &&
            !ReferenceEquals(issuedBinding, observation.Binding)) return false;
        if (observation.Sample is not { } sample ||
            sample.OnGround != (flight.Phase is FlightPhase.AtStand or FlightPhase.Pushback or
                FlightPhase.TaxiOut or FlightPhase.TaxiIn)) return false;
        if (!Open)
        {
            observedSource = source;
            issuedBinding = observation.Binding;
            groundEndpoint = null;
        }
        if (NeedsNavigation(value) && flight.Navigation?.Compare(Flight) != NavigationMode.MatchingLabels)
            return false;
        if (value.Route is not null && routeVerified?.Invoke(value) != true) return false;
        // Keep an acknowledged boundary visible to the compliance monitor at/after crossing.
        // Fresh issue, amendment and readback still require the correct direction.
        if (IsAltitude(value))
        {
            if (!ObserveAltitude(observation, sample)) return false;
            if (tracking) return true;
        }
        return value.Kind switch
        {
            ClearanceKind.Climb => value.AltitudeFeet > sample.AltitudeFeet,
            ClearanceKind.Maintain => Math.Abs(value.AltitudeFeet!.Value - sample.AltitudeFeet) <= 100,
            ClearanceKind.Descend => value.AltitudeFeet < sample.AltitudeFeet,
            _ => true
        };
    }

    partial void OnTransition();
    partial void OnMismatch();
}
