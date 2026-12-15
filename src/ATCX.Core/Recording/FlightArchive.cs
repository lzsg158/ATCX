using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ATCX.Core.Recording;

/// <summary>
/// ATCXREC1 + SHA-256(payload) + bounded JSON. Checksum detects corruption, not authorship.
/// Never use this historical file to resume a session or publish telemetry.
/// </summary>
public static class FlightArchive
{
    public const int MaxBytes = 32 * 1024 * 1024;
    private const int HeaderLength = 40;
    private static ReadOnlySpan<byte> Magic => "ATCXREC1"u8;
    private static readonly JsonSerializerOptions Options = new()
    {
        MaxDepth = 8,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Archive(Guid Session, long Dropped, FlightEvent[] Events);

    public static byte[] Export(FlightRecording recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(recording, Options);
        if (bytes.Length > MaxBytes - HeaderLength) throw new InvalidDataException("Recording too large.");
        var file = new byte[HeaderLength + bytes.Length];
        Magic.CopyTo(file);
        SHA256.HashData(bytes, file.AsSpan(8, 32));
        bytes.CopyTo(file, HeaderLength);
        return file;
    }

    public static FlightRecording Read(ReadOnlySpan<byte> file)
    {
        if (file.Length is <= HeaderLength or > MaxBytes || !file[..8].SequenceEqual(Magic))
            throw new InvalidDataException("Unsupported or invalid recording.");
        var bytes = file[HeaderLength..];
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(file.Slice(8, 32)))
            throw new InvalidDataException("Recording checksum mismatch.");
        try
        {
            // Bound allocations before materializing any event objects.
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = 8 });
            int objects = 0;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.StartObject && ++objects > 2 * FlightRecorder.MaxEvents + 1)
                    throw new InvalidDataException("Too many objects.");
                if (reader.TokenType == JsonTokenType.Null)
                    throw new InvalidDataException("Null entries are not valid recording data.");
            }
            var data = JsonSerializer.Deserialize<Archive>(bytes, Options);
            if (data is null || data.Session == Guid.Empty || data.Events is null ||
                data.Events.Length > FlightRecorder.MaxEvents || data.Dropped < 0 ||
                data.Dropped > long.MaxValue - data.Events.Length ||
                (data.Events.Length == 0 && data.Dropped != 0))
                throw new InvalidDataException("Invalid recording header.");
            // Reject ambiguous JSON including duplicate properties, coercion, or
            // omitted required fields. Schema v1 requires the writer's canonical form.
            if (!bytes.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(data, Options)))
                throw new InvalidDataException("Recording is not canonical.");
            long previous = 0;
            for (var i = 0; i < data.Events.Length; i++)
            {
                var e = data.Events[i];
                if (e is null || e.Sequence != data.Dropped + i + 1 || e.ElapsedTicks < previous ||
                    e.ElapsedTicks > DateTimeOffset.MaxValue.Ticks ||
                    (e.Kind == FlightEventKind.Start) != (e.Sequence == 1) ||
                    (e.Kind == FlightEventKind.Start && e.ElapsedTicks != 0) ||
                    (e.Kind == FlightEventKind.End && i != data.Events.Length - 1) ||
                    !Valid(e)) throw new InvalidDataException("Invalid timeline.");
                previous = e.ElapsedTicks;
            }
            return new(data.Session, data.Dropped, data.Events);
        }
        catch (JsonException error) { throw new InvalidDataException("Invalid recording data.", error); }
    }

    private static bool Valid(FlightEvent e)
    {
        static bool Known<T>(T? value) where T : struct, Enum => !value.HasValue || Enum.IsDefined(value.Value);
        if (!Enum.IsDefined(e.Kind) || !Enum.IsDefined(e.Phase) || !Enum.IsDefined(e.Seat) || e.OwnerRevision < 0 ||
            !Known(e.Language) || !Known(e.Tracking) || !Known(e.Navigation) || !Known(e.Instruction) ||
            !Known(e.Status) || !Known(e.Action)) return false;
        if (e.Traffic is { } traffic && (e.Kind != FlightEventKind.Traffic || traffic.Stale < 0 ||
            traffic.Unclassified < 0 || traffic.Training < 0 || traffic.Ai < 0 || traffic.Multiplayer < 0)) return false;
        var atc = e.Kind == FlightEventKind.AtcContact;
        var clearance = e.Kind == FlightEventKind.Clearance;
        if (e.Language.HasValue != (atc || e.Kind == FlightEventKind.PilotReport) ||
            e.Tracking.HasValue != atc || e.Navigation.HasValue != atc ||
            e.Accepted.HasValue != (e.Kind is FlightEventKind.ControllerInput or FlightEventKind.Readback) ||
            e.Action.HasValue != (e.Kind == FlightEventKind.ControllerInput) ||
            e.ClearanceId.HasValue != (clearance || e.Kind == FlightEventKind.Readback) ||
            e.Instruction.HasValue != clearance || e.Status.HasValue != clearance ||
            (clearance && e.ClearanceId <= 0) || (!clearance && e.AltitudeFeet.HasValue)) return false;
        return true;
    }
}
