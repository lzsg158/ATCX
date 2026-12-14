using System.Collections.Immutable;
using System.Text.Json;
using ATCX.Core.Continuity;

namespace ATCX.Core.Control;

public sealed partial class ClearanceSession
{
    // A host may persist these UTF-8 bytes beside its *own* trusted scenario record.
    // This payload is historical data, not proof of identity or authorization. Never
    // import a pilot attachment or automatically match a scenario by callsign.
    private sealed record Archive(int Version, FlightIdentity Flight, DateTimeOffset CapturedAt,
        long LastId, ImmutableList<AltitudeAuditEntry> Entries);

    public byte[] ExportAltitudeAudit(DateTimeOffset now)
    {
        if (IsLate(now) || flight.AltitudeSession != altitudeSession)
            throw new InvalidOperationException("Cannot export a prior altitude session or time.");
        Advance(now);
        return JsonSerializer.SerializeToUtf8Bytes(new Archive(1, Flight, now.ToUniversalTime(),
            LastAltitudeId, flight.AltitudeHistory.Entries));
    }

    /// <summary>Explicit import to an empty session only. Recover append history and replay
    /// floor, never a controller, command, approval, readback, timer, target or mirror.</summary>
    public bool TryRestoreAltitudeAudit(ReadOnlySpan<byte> utf8, DateTimeOffset now, bool confirmed)
    {
        if (!confirmed || utf8.Length is 0 or > 16_777_216 || Current is not null ||
            flight.AltitudeSession != altitudeSession || AltitudeAudit.Count != 0 ||
            !Connected || IsLate(now) || runwaySession.Retired) return false;
        Archive? saved;
        try { saved = JsonSerializer.Deserialize<Archive>(utf8); }
        catch (JsonException) { return false; }
        if (saved is not { Version: 1, Entries.Count: > 0 } || saved.Flight != Flight ||
            saved.CapturedAt > now || saved.CapturedAt.Offset != TimeSpan.Zero) return false;

        long last = 0;
        var sequence = 0;
        DateTimeOffset latest = DateTimeOffset.MinValue;
        foreach (var e in saved.Entries)
        {
            if (e is null || e.Sequence != ++sequence || e.Session == Guid.Empty ||
                !Enum.IsDefined(e.Action) || !Enum.IsDefined(e.Failure) || e.At.Offset != TimeSpan.Zero)
                return false;
            if (e.Failure != ClearanceFailure.None) continue; // may be out of order by design
            if (e.At < latest || e.At > saved.CapturedAt) return false;
            latest = e.At;
            if (e.Action is not (AltitudeAction.Issue or AltitudeAction.Amend)) continue;
            if (e.Id <= last || e.Id == long.MaxValue ||
                e.Kind is not (ClearanceKind.Climb or ClearanceKind.Maintain or ClearanceKind.Descend) ||
                e.AltitudeFeet is not (> 0 and <= 60000) || e.Status != ClearanceStatus.AwaitingReadback)
                return false;
            last = e.Id;
        }
        if (last != saved.LastId) return false;
        flight.AltitudeHistory = new(saved.Entries, last, now);
        BindAltitudeHistory();
        return true;
    }
}
