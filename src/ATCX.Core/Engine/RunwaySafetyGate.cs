using ATCX.Core.Acc;
using ATCX.Core.Domain;

namespace ATCX.Core.Engine;

/// <summary>Simulator-provided evidence for one explicitly identified runway direction.
/// A missing traffic conflict assessment is unknown, never "no traffic".</summary>
public sealed record RunwayEvidence(OperationalContext Context, DateTimeOffset ObservedAt,
    DateTimeOffset TrafficAt, bool? ConflictingTraffic);

public enum RunwayStatus
{
    Unknown, WrongRunway, ReadOnly, Stale, Unverified, Occupied, TrafficConflict, Reserved, Clear
}

/// <summary>Share one instance across simulated flights. A clear observation is not a
/// clearance: only a Tower clearance session can reserve a physical runway.</summary>
public sealed partial class RunwaySafetyGate
{
    private readonly record struct Strip(string Airport, int Number, char Side);

    private sealed class State
    {
        public RunwayEvidence? Latest;
        public DateTimeOffset LastEvent;
        public DateTimeOffset? ClosedThrough;
        public object? Holder;
        public readonly HashSet<Hold> Occupants = new();
        public bool Crossing, Revoked;

        public void Close(DateTimeOffset now)
        {
            Revoked = true;
            Latest = null;
            LastEvent = now;
            ClosedThrough = now;
        }
    }

    private readonly object sync = new();
    private readonly Dictionary<Strip, State> strips = new();

    // Opposite directions (e.g. 17L and 35R) consume a single resource. Never guess
    // aliases such as "7", a bare heading, or a user-entered airport name.
    private static bool TryStrip(string? airport, string? runway, out Strip strip)
    {
        strip = default;
        if (airport is not { Length: 4 } || !airport.All(char.IsAsciiLetterUpper) ||
            runway is not { Length: 2 or 3 } || !char.IsAsciiDigit(runway[0]) ||
            !char.IsAsciiDigit(runway[1]) || (runway.Length == 3 && runway[2] is not ('L' or 'C' or 'R')))
            return false;
        var number = (runway[0] - '0') * 10 + runway[1] - '0';
        if (number is < 1 or > 36) return false;
        var side = runway.Length == 3 ? runway[2] : ' ';
        if (number > 18)
        {
            number -= 18;
            side = side switch { 'L' => 'R', 'R' => 'L', _ => side };
        }
        strip = new(airport, number, side);
        return true;
    }

    internal static bool Identified(string? airport, string? runway) => TryStrip(airport, runway, out _);

    public static bool SameStrip(string airport, string runway, string otherAirport, string otherRunway) =>
        TryStrip(airport, runway, out var left) && TryStrip(otherAirport, otherRunway, out var right) &&
        left == right;

    private static bool Fresh(RunwayEvidence evidence, DateTimeOffset now) =>
        evidence.ObservedAt <= now && now - evidence.ObservedAt <= TimeSpan.FromSeconds(5) &&
        TrafficAttribution.Fresh(evidence.TrafficAt, now);

    private static RunwayStatus Assess(string airport, string runway, RunwayEvidence? evidence, DateTimeOffset now)
    {
        if (evidence?.Context is not { } c) return RunwayStatus.Unknown;
        if (c.AirportIcao != airport || c.ActiveRunway != runway) return RunwayStatus.WrongRunway;
        if (c.Authority != AuthorityMode.AuthorizedSimulation) return RunwayStatus.ReadOnly;
        if (!Fresh(evidence, now) || !c.TrafficPictureFresh || !c.WeatherCurrent) return RunwayStatus.Stale;
        if (!c.RunwayStatusVerified || c.RunwayOccupied is null || evidence.ConflictingTraffic is null)
            return RunwayStatus.Unverified;
        if (c.RunwayOccupied.Value) return RunwayStatus.Occupied;
        return evidence.ConflictingTraffic.Value ? RunwayStatus.TrafficConflict : RunwayStatus.Clear;
    }

    // Pure input check for sequencing, not a test for an existing reservation.
    public static bool IsClear(string airport, string runway, RunwayEvidence? evidence, DateTimeOffset now) =>
        TryStrip(airport, runway, out _) && Assess(airport, runway, evidence, now) == RunwayStatus.Clear;

    public RunwayStatus Inspect(string airport, string runway, DateTimeOffset now)
    {
        if (!TryStrip(airport, runway, out var key)) return RunwayStatus.WrongRunway;
        lock (sync)
        {
            if (!strips.TryGetValue(key, out var slot)) return RunwayStatus.Unknown;
            if (slot.Occupants.Count > 0) return RunwayStatus.Occupied;
            if (now < slot.LastEvent) return RunwayStatus.Stale;
            var status = Assess(airport, runway, slot.Latest, now);
            return status == RunwayStatus.Clear && slot.Holder != null ? RunwayStatus.Reserved : status;
        }
    }

    // true = accepted an update, including occupied/unsafe observations. Never a clearance.
    public bool Publish(RunwayEvidence? evidence, DateTimeOffset now)
    {
        if (evidence?.Context is not { } c || !TryStrip(c.AirportIcao, c.ActiveRunway, out var key)) return false;
        lock (sync)
        {
            if (!strips.TryGetValue(key, out var slot)) strips[key] = slot = new State();
            if (now < slot.LastEvent || evidence.ObservedAt <= slot.ClosedThrough ||
                evidence.TrafficAt <= slot.ClosedThrough) return false;
            if (slot.Latest is { } previous)
            {
                if (previous == evidence ||
                    (evidence.ObservedAt < previous.ObservedAt && evidence.TrafficAt <= previous.TrafficAt))
                    return false;

                // An inconsistent same-time sample or crossing source timelines
                // must not overwrite a newer restriction with an older "clear".
                if (evidence.ObservedAt <= previous.ObservedAt || evidence.TrafficAt < previous.TrafficAt ||
                    (evidence.TrafficAt == previous.TrafficAt &&
                     evidence.ConflictingTraffic != previous.ConflictingTraffic))
                {
                    slot.Close(now);
                    return false;
                }
                if (!Fresh(previous, now) || c.ActiveRunway != previous.Context.ActiveRunway) slot.Revoked = true;
            }
            if (!Fresh(evidence, now)) { slot.Close(now); return false; }
            slot.LastEvent = now;
            slot.Latest = evidence;
            // Occupancy is expected during movement. Loss of verification, traffic
            // conflict or provider withdrawal still interrupts authorization.
            var status = Assess(key.Airport, c.ActiveRunway!, evidence, now);
            if ((status != RunwayStatus.Clear && !(status == RunwayStatus.Occupied &&
                    slot.Occupants.Count > 0 && evidence.ConflictingTraffic == false)) ||
                (slot.Crossing && !c.TaxiRouteVerified))
                slot.Revoked = true; // even if a new clear sample arrives before the next readback
            return true;
        }
    }

    // The provider must withdraw the affected strip on disconnect or missing data.
    public void Withdraw(string airport, string runway, DateTimeOffset now)
    {
        if (!TryStrip(airport, runway, out var key)) return;
        lock (sync)
        {
            if (!strips.TryGetValue(key, out var slot)) strips[key] = slot = new State();
            if (now >= slot.LastEvent) slot.Close(now);
        }
    }

    internal sealed record Lease(OperationalContext Context, Func<bool> Reserve,
        Func<DateTimeOffset, bool> Validate, Func<DateTimeOffset, bool> Intact, Action<DateTimeOffset> Release);

    // A physical hold is independent of the authorization. Even an unauthorized
    // incursion must exclude competing aircraft; it cannot release another hold.
    internal sealed record Occupation(bool Authorized, Action<DateTimeOffset> Vacate);

    internal Occupation? Occupy(string airport, string runway, Lease? lease, DateTimeOffset now, Session owner)
    {
        if (!TryStrip(airport, runway, out var key)) return null;
        lock (sync)
        {
            if (!strips.TryGetValue(key, out var slot)) strips[key] = slot = new State();
            if (owner.Retired) return null;
            var authorized = slot.Occupants.Count == 0 && lease?.Context.AirportIcao == airport &&
                lease.Context.ActiveRunway == runway && lease.Validate(now);
            if (!authorized) slot.Revoked = true;
            if (now > slot.LastEvent) slot.LastEvent = now;
            owner.Entered = true;
            var hold = new Hold(slot, owner, airport, runway, now);
            slot.Occupants.Add(hold);
            void Vacate(DateTimeOffset at)
            {
                lock (sync)
                {
                    if (owner.Retired || !slot.Occupants.Remove(hold)) return;
                    slot.Close(at < slot.LastEvent ? slot.LastEvent : at);
                }
            }
            return new(authorized, Vacate);
        }
    }

    internal Lease? Prepare(string airport, string runway, bool crossing, DateTimeOffset now)
    {
        if (!TryStrip(airport, runway, out var key)) return null;
        lock (sync)
        {
            if (!strips.TryGetValue(key, out var slot) || slot.Latest is not { } initial ||
                now < slot.LastEvent || slot.Holder != null || slot.Occupants.Count > 0 ||
                !IsClear(airport, runway, initial, now) ||
                (crossing && !initial.Context.TaxiRouteVerified)) return null;

            // A private identity, not a callsign or a per-flight clearance number.
            var token = new object();
            bool Reserve()
            {
                lock (sync)
                {
                    if (slot.Holder != null || slot.Occupants.Count > 0 ||
                        !ReferenceEquals(initial, slot.Latest) || now < slot.LastEvent)
                        return false;
                    slot.Holder = token;
                    slot.Crossing = crossing;
                    slot.Revoked = false;
                    slot.LastEvent = now;
                    return true;
                }
            }
            bool Validate(DateTimeOffset at)
            {
                lock (sync)
                {
                    if (slot.Holder != token || slot.Revoked || at < slot.LastEvent) return false;
                    slot.LastEvent = at;
                    if (!IsClear(airport, runway, slot.Latest, at)) slot.Revoked = true;
                    return !slot.Revoked;
                }
            }
            void Release(DateTimeOffset at)
            {
                lock (sync)
                {
                    if (slot.Holder != token) return;
                    slot.Holder = null;
                    // Cancellation, completion and expiry never establish runway vacancy.
                    slot.Close(at < slot.LastEvent ? slot.LastEvent : at);
                }
            }
            bool Intact(DateTimeOffset at)
            {
                lock (sync)
                {
                    if (slot.Holder != token || slot.Revoked || at < slot.LastEvent) return false;
                    slot.LastEvent = at;
                    // Publish already latched every unsafe observation. A quiet
                    // provider must not extend even an otherwise valid movement.
                    if (slot.Latest is not { } latest || !Fresh(latest, at)) slot.Revoked = true;
                    return !slot.Revoked;
                }
            }
            return new(initial.Context, Reserve, Validate, Intact, Release);
        }
    }
}
