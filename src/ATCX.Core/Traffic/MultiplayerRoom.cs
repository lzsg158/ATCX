using System.Text.Json;
using ATCX.Core.Acc;

namespace ATCX.Core.Traffic;

/// <summary>
/// Cooperative multiplayer over a private shared directory. The room ACL is
/// the trust boundary. Only explicitly configured peers are read. No discovery,
/// account identifiers, simulator object bindings or client-supplied source types.
/// </summary>
public sealed class MultiplayerRoom
{
    private sealed record Frame(string Peer, DateTimeOffset Session, DateTimeOffset Observed,
        string Callsign, string? Model, double? Latitude, double? Longitude, double? Altitude,
        double? Speed, double? Heading, double? VerticalSpeed, bool Visible);
    private readonly TrafficPicture picture;
    private readonly Dictionary<string, TrafficProvider> writers;
    private readonly TimeProvider time;
    private readonly string directory, local;
    private readonly string[] peers;
    private readonly Dictionary<string, (DateTimeOffset Session, DateTimeOffset Stamp)> accepted = new();
    private DateTimeOffset? session;
    private DateTimeOffset lastSent;
    private bool visible;

    public MultiplayerRoom(TrafficRegistry registry, string directory, string local, IEnumerable<string> peers,
        TimeProvider? clock = null)
    {
        picture = registry.Picture;
        time = clock ?? TimeProvider.System;
        this.directory = Path.GetFullPath(directory);
        this.local = Token(local);
        this.peers = peers.Select(Token).Where(p => p != this.local).Distinct().ToArray();
        if (this.peers.Length is 0 or > 128) throw new ArgumentException("Specify 1–128 other peers.");
        // A configured peer can report only its own independent positions.
        writers = this.peers.ToDictionary(peer => peer, peer =>
            registry.Register("Peer." + peer, AccTrafficSource.MultiplayerAircraft, TrafficAccess.Positions));
        picture.ExpectPeers(this.peers);
    }

    private static string Token(string name) => name.Length is > 0 and <= 40 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? name.ToUpperInvariant() : throw new ArgumentException("Invalid multiplayer peer name.");

    private string FileFor(string peer) => Path.Combine(directory, $"atcx-{peer}.json");

    // Single background worker. A failed read cannot extend the last position's six-second lease.
    public async Task<int> ExchangeAsync(bool shareOwn, CancellationToken token = default)
    {
        var errors = 0;
        if (shareOwn)
        {
            try { await SendAsync(token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors++; }
        }
        foreach (var peer in peers)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await using var stream = new FileStream(FileFor(peer), FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
                if (stream.Length is <= 0 or > 4096) { errors++; continue; }
                var bytes = new byte[stream.Length];
                await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                if (JsonSerializer.Deserialize<Frame>(bytes) is not { } frame || !Receive(peer, frame))
                    errors++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { errors++; }
        }
        return errors;
    }

    private async Task SendAsync(CancellationToken token)
    {
        var own = picture.Read().Targets.SingleOrDefault(t => t.Confidence == OriginConfidence.Own);
        var t = own?.Track;
        var canShare = t != null && t.GroundSpeedKnots != null && t.Callsign != "OWN";
        if (!canShare && !visible) return;
        var stamp = canShare ? t!.UpdatedAtUtc : time.GetUtcNow();
        if (stamp <= lastSent) return;
        session ??= stamp;
        var frame = canShare
            ? new Frame(local, session.Value, stamp, t!.Callsign, own!.AircraftModel,
                t.Position.Latitude, t.Position.Longitude, t.AltitudeFeet, t.GroundSpeedKnots,
                t.TrackDegrees, t.VerticalSpeedFpm, true)
            : new Frame(local, session.Value, stamp, "", null, null, null, null, null, null, null, false);
        var destination = FileFor(local);
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(frame), token).ConfigureAwait(false);
            File.Move(temp, destination, true);
            visible = canShare;
            lastSent = stamp;
            if (!visible) session = null;
        }
        finally { File.Delete(temp); }
    }

    private bool Receive(string peer, Frame f)
    {
        if (peer != f.Peer || f.Session > f.Observed || f.Session == default ||
            !TrafficAttribution.Fresh(f.Observed, time.GetUtcNow())) return false;
        if (accepted.TryGetValue(peer, out var old))
        {
            if (f.Session < old.Session || f.Observed < old.Stamp) return false;
            if (f.Observed == old.Stamp) return true;
        }
        var provider = writers[peer];
        if (!f.Visible)
        {
            if (!picture.TryReplaceProvider(provider, f.Observed, [])) return false;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(f.Callsign) || f.Callsign.Length > 32 || f.Callsign.Any(char.IsControl) ||
                f.Model?.Length > 128 || f.Model?.Any(char.IsControl) == true ||
                f.Latitude is not (>= -90 and <= 90) || f.Longitude is not (>= -180 and <= 180) ||
                f.Altitude is not (>= -2000 and <= 100000) || f.Speed is not (>= 0 and <= 1500) ||
                f.Heading is not (>= 0 and < 360) || f.VerticalSpeed is not (>= -30000 and <= 30000)) return false;
            var track = SimConnectAccTrackAdapter.FromAiAircraft(peer, f.Callsign, f.Latitude.Value, f.Longitude.Value,
                f.Altitude.Value, f.Speed.Value, f.Heading.Value, f.Observed, f.VerticalSpeed.Value)
                with { Source = AccTrafficSource.MultiplayerAircraft };
            if (!picture.TryReplaceProvider(provider, f.Observed, [new(track, f.Model)])) return false;
        }
        accepted[peer] = (f.Session, f.Observed);
        return true;
    }
}
