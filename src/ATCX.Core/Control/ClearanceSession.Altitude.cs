using System.Collections.Immutable;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Vertical;

namespace ATCX.Core.Control;

public enum AltitudeAction
{
    Issue, Amend, Readback, Repeat, Complete, Cancel, Reject, Supersede, Interrupt, Expire, Restart, Query
}

/// <summary>Historical observation only. Attempted values are never executable instructions.
/// Sequence is append order; rejected late inputs keep their original timestamps.</summary>
public sealed record AltitudeAuditEntry(int Sequence, Guid Session, DateTimeOffset At, AltitudeAction Action,
    long Id, long? RelatedId, ClearanceKind? Kind, int? AltitudeFeet, ControllerPosition Owner,
    long OwnerRevision, ClearanceStatus? Status, ClearanceFailure Failure, Guid? MirrorId);

internal sealed record AltitudeJournal(ImmutableList<AltitudeAuditEntry> Entries, long LastId, DateTimeOffset? AsOf)
{
    internal static readonly AltitudeJournal Empty = new([], 0, null);
}

public sealed partial class ClearanceSession
{
    // Private, non-injectable projection. A manager entry alone never authorizes anything.
    private readonly AltitudeClearanceManager altitudeMirror = new();
    private readonly Guid altitudeSession = Guid.NewGuid();
    private AltitudeClearance? mirrored;
    private DateTimeOffset? issuedAfterMissedApproach;
    private FlightObservation? altitudeObservation;
    private double readbackFeet;
    internal DateTimeOffset? VerticalReconnectedAt { get; private set; }
    internal Func<DateTimeOffset, bool>? VerticalOwnerValid { get; set; }
    internal Func<ClearanceKind, DateTimeOffset, bool>? VerticalReentryValid { get; set; }

    public IReadOnlyList<AltitudeAuditEntry> AltitudeAudit => flight.AltitudeHistory.Entries;
    public long LastAltitudeId => flight.AltitudeHistory.LastId;

    private void BindAltitudeHistory()
    {
        flight.AltitudeSession = altitudeSession;
        if (flight.AltitudeHistory is { AsOf: { } at, Entries.Count: > 0 })
        {
            lastEvent = at;
            Journal(AltitudeAction.Restart, LastAltitudeId, null, at);
            notice = Notice.Restored;
        }
    }

    private static bool IsAltitude(ClearanceInstruction? instruction) =>
        instruction?.Kind is ClearanceKind.Climb or ClearanceKind.Descend or ClearanceKind.Maintain;

    private bool VerticalAuthorityValid(ClearanceInstruction instruction, DateTimeOffset now) =>
        !IsAltitude(instruction) ||
        (!AltitudeAuditPersistenceFaulted &&
         flight.AltitudeSession == altitudeSession && !runwaySession.Retired &&
         VerticalOwnerValid?.Invoke(now) != false &&
         (!flight.LastGoAroundAt.HasValue || VerticalReentryValid?.Invoke(instruction.Kind, now) == true) &&
         (!Open || issuedAfterMissedApproach == flight.LastGoAroundAt));

    /// <summary>Re-check live ownership, phase, telemetry and time on the flight loop.
    /// Never substitute Current, an audit row, a plan or a manager record for this check.</summary>
    public ClearanceRecord? GetVerifiedAltitude(DateTimeOffset now)
    {
        if (IsLate(now))
        {
            if (IsAltitude(Current?.Instruction))
                Journal(AltitudeAction.Query, Current!.Id, null, now, failure: ClearanceFailure.OutOfOrder);
            return null;
        }
        Advance(now);
        if (!Connected || Current is not { Status: ClearanceStatus.Active } active ||
            !IsAltitude(active.Instruction)) return null;
        if (mirrored is not null && altitudeMirror.GetActive(Flight.Callsign, now.ToUniversalTime()) == mirrored &&
            mirrored.ControllerPosition == active.Owner.ToString() &&
            mirrored.ClearedAltitudeFeet == active.Instruction.AltitudeFeet &&
            mirrored.ExpiresAtUtc == active.ExpiresAt) return active;
        Failure = ClearanceFailure.InsufficientEvidence;
        Finish(ClearanceStatus.Interrupted, now);
        return null;
    }

    /// <summary>Compare-and-replace on the trusted controller path. Reject before mutating.
    /// A new id, new 45-second window and matching readback are mandatory. Never extend
    /// the old mirror with Amend: it would be active before the new readback.</summary>
    public bool TryAmendAltitude(long expectedId, long newId, ClearanceInstruction instruction,
        OperationalContext? context, DateTimeOffset now)
    {
        bool Reject(ClearanceFailure failure)
        {
            Journal(AltitudeAction.Amend, newId, instruction, now, expectedId, failure);
            return Deny(failure);
        }

        if (!Open || Current!.Id != expectedId || !IsAltitude(Current.Instruction) ||
            newId == long.MaxValue || newId <= Math.Max(expectedId, LastAltitudeId) || IsLate(now) || now == DateTimeOffset.MaxValue)
            return Reject(ClearanceFailure.OutOfOrder);
        Advance(now);
        if (!Open) return Reject(Failure);
        if (!IsAltitude(instruction) || !ValidShape(instruction) || Current.Instruction == instruction)
            return Reject(ClearanceFailure.InvalidParameters);
        var seat = Current.Owner;
        if (!Check(instruction, seat, context, now)) return Reject(Failure);
        Finish(ClearanceStatus.Cancelled, now, newId);
        var published = Publish(newId, instruction, seat, now, expectedId);
        var persistenceFailed = AltitudeAuditPersistenceFaulted;
        if (persistenceFailed && Open && !IsLate(now)) Advance(now);
        return published && !persistenceFailed;
    }

    // Only an already acknowledged instruction may follow compatible motion.
    // This never promotes a pending readback, changes seat or authorizes a new target.
    private bool AltitudeTransitionAllowed(ClearanceRecord item) =>
        item.Status == ClearanceStatus.Active && IsAltitude(item.Instruction) &&
        Permitted(item.Instruction.Kind, item.Owner, flight.Phase) &&
        (item.Phase, flight.Phase, item.Instruction.Kind) is
            (FlightPhase.Climb, FlightPhase.Cruise, ClearanceKind.Climb or ClearanceKind.Maintain) or
            (FlightPhase.Cruise, FlightPhase.Descent, ClearanceKind.Descend) or
            (FlightPhase.Descent, FlightPhase.Approach, ClearanceKind.Descend or ClearanceKind.Maintain);

    // MaxValue denotes no scheduled expiry, not unbounded evidence. The event
    // loop must continue to validate this very stream within FlightSample's
    // freshness window. Polls and repeat requests cannot move its sample clock.
    private bool ObserveAltitude(FlightObservation observation, FlightSample sample)
    {
        if (sample.At <= VerticalReconnectedAt || observation.Binding is null) return false;
        // Check the sample actually captured here, not just the one seen by
        // the owner/reentry callback before a concurrent mailbox update.
        if (flight.LastGoAroundAt is { } missed &&
            (sample.At <= missed || flight.PredatesPhase(sample))) return false;
        if (Open)
        {
            if (altitudeObservation?.Sample is not { } previous ||
                !ReferenceEquals(observation.Binding, altitudeObservation.Binding)) return false;
            if (Current!.Status == ClearanceStatus.Active)
            {
                if (!previous.IsUsable(sample.At)) return false;
                if (flight.Phase != Current.Phase &&
                    (sample.At <= Current.UpdatedAt || !TransitionConfirmed(Current, sample))) return false;
            }
        }
        altitudeObservation = observation;
        return true;
    }

    private bool TransitionConfirmed(ClearanceRecord item, FlightSample sample) => flight.Phase switch
    {
        FlightPhase.Cruise => Math.Abs(sample.VerticalSpeedFpm) <= 100 &&
            Math.Abs(sample.AltitudeFeet - item.Instruction.AltitudeFeet!.Value) <= 100,
        FlightPhase.Descent => sample.VerticalSpeedFpm < -300,
        FlightPhase.Approach => sample.VerticalSpeedFpm <= 100,
        _ => false
    };

    // An explicit Finish still needs an observation newer than the readback,
    // positive progress and a settled level on the permitted side of the limit.
    // Maintain is a restriction: the controller must cancel or supersede it.
    private bool ReachedAltitude(ClearanceRecord item)
    {
        if (altitudeObservation?.Sample is not { } sample || sample.At <= item.UpdatedAt ||
            Math.Abs(sample.VerticalSpeedFpm) >= 100) return false;
        var target = item.Instruction.AltitudeFeet!.Value;
        return item.Instruction.Kind switch
        {
            ClearanceKind.Climb => sample.AltitudeFeet > readbackFeet && sample.VerticalSpeedFpm >= 0 &&
                target - sample.AltitudeFeet is >= 0 and <= 100,
            ClearanceKind.Descend => sample.AltitudeFeet < readbackFeet &&
                sample.AltitudeFeet - target is >= 0 and <= 100 &&
                (sample.AltitudeFeet > target || sample.VerticalSpeedFpm >= 0),
            _ => false
        };
    }

    private bool MirrorReadback(ClearanceRecord active)
    {
        if (altitudeObservation?.Sample is not { } sample) return false;
        var result = altitudeMirror.Issue(Flight.Callsign, active.Owner.ToString(),
            active.Instruction.AltitudeFeet!.Value, active.UpdatedAt.ToUniversalTime(), active.ExpiresAt.ToUniversalTime());
        if (!result.Succeeded) return false;
        readbackFeet = sample.AltitudeFeet;
        mirrored = result.Clearance;
        return true;
    }

    private void CloseAltitude(ClearanceRecord item, DateTimeOffset now, long? replacedBy)
    {
        if (mirrored is { } old)
        {
            var utc = now.ToUniversalTime();
            if (utc >= old.ExpiresAtUtc) altitudeMirror.GetActive(Flight.Callsign, utc);
            else altitudeMirror.Revoke(old.Id, old.Revision, utc);
        }
        var action = item.Status switch
        {
            ClearanceStatus.Cancelled => replacedBy.HasValue ? AltitudeAction.Supersede : AltitudeAction.Cancel,
            ClearanceStatus.Completed => AltitudeAction.Complete,
            ClearanceStatus.Rejected => AltitudeAction.Reject,
            ClearanceStatus.Expired => AltitudeAction.Expire,
            _ => AltitudeAction.Interrupt
        };
        Journal(action, item.Id, item.Instruction, now, replacedBy, Failure);
        mirrored = null;
        if (!replacedBy.HasValue) altitudeObservation = null;
    }

    private bool TrackAltitude(AltitudeAction action, long id, ClearanceInstruction? instruction,
        DateTimeOffset now, bool success, ClearanceFailure? failure = null)
    {
        if (!success && (IsAltitude(instruction) || IsAltitude(Current?.Instruction) ||
            (id > 0 && id == LastAltitudeId)))
            Journal(action, id, instruction, now, failure: failure ?? Failure);
        var persistenceFailed = AltitudeAuditPersistenceFaulted;
        if (persistenceFailed && Open && IsAltitude(Current?.Instruction) && !IsLate(now))
            Advance(now); // Withdraw any pending/active altitude authority immediately.
        return success && !persistenceFailed;
    }

    private void Journal(AltitudeAction action, long id, ClearanceInstruction? instruction, DateTimeOffset now,
        long? related = null, ClearanceFailure failure = ClearanceFailure.None)
    {
        if (flight.AltitudeSession != altitudeSession) return;
        var history = flight.AltitudeHistory;
        var actual = Current?.Id == id && IsAltitude(Current.Instruction) ? Current : null;
        instruction ??= actual?.Instruction;
        var entry = new AltitudeAuditEntry(history.Entries.Count + 1, altitudeSession, now.ToUniversalTime(),
            action, id, related, instruction?.Kind, instruction?.AltitudeFeet,
            actual?.Owner ?? owner(), actual?.OwnerRevision ?? ownerRevision(), actual?.Status, failure, mirrored?.Id);
        bool issued = failure == ClearanceFailure.None && action is AltitudeAction.Issue or AltitudeAction.Amend;
        if (issued) issuedAfterMissedApproach = flight.LastGoAroundAt;
        // A rejected future/old envelope must not advance or rewind the checkpoint clock.
        var watermark = history.AsOf;
        if (lastEvent is { } time && (!watermark.HasValue || time > watermark)) watermark = time;
        flight.AltitudeHistory = new(history.Entries.Add(entry), issued ? id : history.LastId, watermark);
        PersistAltitudeAudit(now);
    }
}
