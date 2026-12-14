using System.Collections.Immutable;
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
        (flight.AltitudeSession == altitudeSession && !runwaySession.Retired &&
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
        return Publish(newId, instruction, seat, now, expectedId);
    }

    private bool MirrorReadback(ClearanceRecord active)
    {
        var result = altitudeMirror.Issue(Flight.Callsign, active.Owner.ToString(),
            active.Instruction.AltitudeFeet!.Value, active.UpdatedAt.ToUniversalTime(), active.ExpiresAt.ToUniversalTime());
        if (!result.Succeeded) return false;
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
    }

    private bool TrackAltitude(AltitudeAction action, long id, ClearanceInstruction? instruction,
        DateTimeOffset now, bool success, ClearanceFailure? failure = null)
    {
        if (!success && (IsAltitude(instruction) || IsAltitude(Current?.Instruction) ||
            (id > 0 && id == LastAltitudeId)))
            Journal(action, id, instruction, now, failure: failure ?? Failure);
        return success;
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
    }
}
