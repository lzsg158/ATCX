using System.Globalization;
using System.Text;

namespace ATCX.Core.Recording;

/// <summary>
/// Offline event viewer, not a simulator. No driver, mailbox, source, voice, or
/// session can be passed to this object. Time is supplied by the caller.
/// </summary>
public sealed class FlightReplay
{
    public FlightRecording Recording { get; }
    public int Index { get; private set; } = -1;
    public FlightEvent? Current => Index < 0 ? null : Recording.Events[Index];
    public TimeSpan Position { get; private set; }
    public TimeSpan Duration { get; }
    public bool AtEnd => Index == Recording.Events.Count - 1;

    public FlightReplay(FlightRecording recording)
    {
        Recording = recording ?? throw new ArgumentNullException(nameof(recording));
        Duration = recording.Events.Count == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(recording.Events[^1].ElapsedTicks);
    }

    public static FlightReplay Load(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        // Not all input streams seek or report an honest length.
        using var copy = new MemoryStream();
        var block = new byte[65536];
        int read;
        while ((read = input.Read(block)) > 0)
        {
            if (read > FlightArchive.MaxBytes - copy.Length)
                throw new InvalidDataException("Recording exceeds the supported size.");
            copy.Write(block, 0, read);
        }
        return new(FlightArchive.Read(copy.GetBuffer().AsSpan(0, checked((int)copy.Length))));
    }

    public void Reset()
    {
        Index = -1;
        Position = TimeSpan.Zero;
    }

    public bool Step()
    {
        if (AtEnd) return false;
        Position = TimeSpan.FromTicks(Recording.Events[++Index].ElapsedTicks);
        return true;
    }

    // Last event at or before the requested time. Earlier than the retained
    // window returns no event, never a fabricated initial state.
    public void Seek(TimeSpan target)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(target, TimeSpan.Zero);
        Position = target > Duration ? Duration : target;
        var lo = 0;
        var hi = Recording.Events.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (Recording.Events[mid].ElapsedTicks <= Position.Ticks) lo = mid + 1;
            else hi = mid;
        }
        Index = lo - 1;
    }

    // Advance returns every newly visible event in original sequence, including
    // simultaneous events. Seek alone deliberately emits nothing.
    public IReadOnlyList<FlightEvent> Advance(TimeSpan elapsed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);
        var first = Index + 1;
        Seek(elapsed >= Duration - Position ? Duration : Position + elapsed);
        var rows = new FlightEvent[Index - first + 1];
        for (var i = 0; i < rows.Length; i++) rows[i] = Recording.Events[first + i];
        return Array.AsReadOnly(rows);
    }

    public void WriteDiagnostics(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        // A closed typed schema avoids formulas, quoted controller text, identities,
        // file paths, and user-provided CSV content. No session GUID in this export.
        writer.Write("dropped,sequence,elapsed_ticks,kind,phase,seat,owner_revision,connected,language,tracking,navigation,action,accepted,clearance_id,instruction,status,altitude_feet,traffic_state,ai,multiplayer,training,unclassified,stale,clock_adjusted\n");
        foreach (var e in Recording.Events)
        {
            var traffic = e.Traffic;
            var status = e.Kind == FlightEventKind.Traffic ? traffic is null ? "Unavailable" : "Observed" : "";
            var row = string.Create(CultureInfo.InvariantCulture,
                $"{Recording.Dropped},{e.Sequence},{e.ElapsedTicks},{e.Kind},{e.Phase},{e.Seat},{e.OwnerRevision},{e.Connected},{e.Language},{e.Tracking},{e.Navigation},{e.Action},{e.Accepted},{e.ClearanceId},{e.Instruction},{e.Status},{e.AltitudeFeet},{status},{traffic?.Ai},{traffic?.Multiplayer},{traffic?.Training},{traffic?.Unclassified},{traffic?.Stale},{e.ClockAdjusted}\n");
            writer.Write(row);
        }
    }
}
